using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace NUCFix.Core
{
    internal sealed class ReplayItem
    {
        public string Key;
        public string Value;
        public string Status;
        public int Attempts;
        public DateTime NextAttemptUtc;
    }

    // One startup replay round per Core process. The item list is fixed when the process
    // starts; a console write confirmed later only removes that item from this round and is
    // saved for the next process. The controller never touches the backend: the worker calls
    // Tick, executes the returned item through the single-writer queue and reports back.
    internal sealed class ReplayController
    {
        public const int MaxAttempts = 3;
        public const int StableWindowMs = 30000;
        private static readonly int[] BackoffMs = { 1000, 3000 };

        private readonly object _gate = new object();
        private readonly List<ReplayItem> _items = new List<ReplayItem>();
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Func<DateTime> _clock;
        private readonly Logger _log;

        private string _state;
        private string _error = "";
        private string _savedUtc = "";
        private DateTime _startedUtc;
        private DateTime _finishedUtc;
        private string _scheduledKey = "";
        private bool _roundDone;

        public ReplayController(DesiredState saved, string loadError, Func<DateTime> clock, Logger log)
        {
            _clock = clock != null ? clock : delegate { return DateTime.UtcNow; };
            _log = log;
            _error = loadError ?? "";

            if (saved != null)
            {
                foreach (KeyValuePair<string, string> item in saved.Items)
                {
                    if (ReplayItems.IsReplayableValue(item.Key, item.Value))
                        _values[item.Key] = item.Value;
                }
                _savedUtc = saved.SavedUtc ?? "";
            }

            foreach (string key in ReplayItems.Order)
            {
                string value;
                if (!_values.TryGetValue(key, out value)) continue;

                ReplayItem item = new ReplayItem();
                item.Key = key;
                item.Value = value;
                item.Status = "pending";
                item.NextAttemptUtc = DateTime.MinValue;

                if (key == "whisperFps" && !WhisperFpsApplicableLocked())
                    item.Status = "skipped";

                // Startup must never light a keyboard the user left off. Without a saved
                // switch that confirms "on", the color and brightness items stay skipped.
                if (IsKeyboardProfileKey(key) && !KeyboardProfileApplicableLocked())
                    item.Status = "skipped";

                _items.Add(item);
            }

            if (_items.Count == 0)
            {
                _state = "none";
                _roundDone = true;
            }
            else
            {
                _state = "waiting";
            }
        }

        public bool Done
        {
            get { lock (_gate) return _roundDone; }
        }

        public ReplayItem Tick(DateTime now, bool connected, bool stable, bool oldConsole)
        {
            lock (_gate)
            {
                if (_roundDone) return null;
                if (_scheduledKey.Length != 0) return null;

                if (!connected)
                {
                    _state = "waiting";
                    _error = "backend disconnected";
                    return null;
                }

                if (oldConsole)
                {
                    _state = "waiting";
                    _error = "old console is running";
                    return null;
                }

                if (!stable)
                {
                    _state = "waiting";
                    if (_error == "backend disconnected" || _error == "old console is running") _error = "";
                    return null;
                }

                if (_error == "backend disconnected" || _error == "old console is running") _error = "";
                _state = "replaying";
                if (_startedUtc == DateTime.MinValue)
                {
                    _startedUtc = now;
                    Write("startup replay started items=" + _items.Count.ToString(CultureInfo.InvariantCulture));
                }

                ReplayItem due = null;
                bool retryPending = false;
                foreach (ReplayItem item in _items)
                {
                    if (item.Status != "pending") continue;
                    if (item.NextAttemptUtc <= now)
                    {
                        due = item;
                        break;
                    }
                    retryPending = true;
                }

                if (due == null)
                {
                    if (retryPending) return null;
                    FinishLocked(now);
                    return null;
                }

                due.Status = "writing";
                _scheduledKey = due.Key;
                return due;
            }
        }

        public bool ShouldRun(ReplayItem item)
        {
            lock (_gate)
            {
                return !_roundDone && _scheduledKey == item.Key && item.Status == "writing";
            }
        }

        public void Complete(ReplayItem item, bool confirmed, string error)
        {
            lock (_gate)
            {
                if (_scheduledKey != item.Key) return;
                _scheduledKey = "";

                if (item.Status == "done" || item.Status == "skipped" || item.Status == "failed") return;
                item.Attempts++;

                if (confirmed)
                {
                    item.Status = "done";
                }
                else
                {
                    _error = error ?? "";
                    if (item.Attempts >= MaxAttempts)
                    {
                        item.Status = "failed";
                    }
                    else
                    {
                        item.Status = "pending";
                        item.NextAttemptUtc = _clock().AddMilliseconds(
                            BackoffMs[Math.Min(item.Attempts - 1, BackoffMs.Length - 1)]);
                    }
                }

                if (!_roundDone && AllSettledLocked()) FinishLocked(_clock());
            }
        }

        public void Interrupted(ReplayItem item)
        {
            lock (_gate)
            {
                if (_scheduledKey == item.Key) _scheduledKey = "";
                if (item.Status == "writing") item.Status = "pending";
            }
        }

        // A confirmed console write is already live, so it must not be replayed later in
        // this round. The value still belongs to the persisted set for the next process.
        public bool NoteManualConfirmed(string item, string canonical)
        {
            string key;
            if (!ReplayItems.TryKeyFor(item, canonical, out key)) return false;

            lock (_gate)
            {
                _values[key] = canonical;

                foreach (ReplayItem replay in _items)
                {
                    if (replay.Key != key) continue;
                    if (_scheduledKey == key) _scheduledKey = "";
                    if (replay.Status == "pending" || replay.Status == "writing" || replay.Status == "skipped")
                        replay.Status = "done";
                }

                if (!_roundDone && AllSettledLocked()) FinishLocked(_clock());
                return true;
            }
        }

        // A table restored to the factory rows leaves no desired state behind, so the key is
        // dropped instead of replayed on the next process.
        public bool NoteManualRemoved(string item, string canonical)
        {
            string key;
            if (!ReplayItems.TryKeyFor(item, canonical, out key)) return false;

            lock (_gate)
            {
                _values.Remove(key);

                foreach (ReplayItem replay in _items)
                {
                    if (replay.Key != key) continue;
                    if (_scheduledKey == key) _scheduledKey = "";
                    if (replay.Status == "pending" || replay.Status == "writing" || replay.Status == "skipped")
                        replay.Status = "done";
                }

                if (!_roundDone && AllSettledLocked()) FinishLocked(_clock());
                return true;
            }
        }

        // Drops a persisted key by name rather than by write item. A display mode recover is
        // transient, but the stale displayModeConfig.<mode> entry must not replay the pre-recover
        // edit on the next process, so the caller removes that key explicitly.
        public bool NoteManualRemovedKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;

            lock (_gate)
            {
                bool removed = _values.Remove(key);

                foreach (ReplayItem replay in _items)
                {
                    if (replay.Key != key) continue;
                    if (_scheduledKey == key) { _scheduledKey = ""; removed = true; }
                    if (replay.Status == "pending" || replay.Status == "writing" || replay.Status == "skipped")
                    {
                        replay.Status = "done";
                        removed = true;
                    }
                }

                if (!_roundDone && AllSettledLocked()) FinishLocked(_clock());
                return removed;
            }
        }

        public bool TryGetDesiredValue(string key, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;
            lock (_gate)
            {
                return _values.TryGetValue(key, out value);
            }
        }

        public DesiredState ValuesState()
        {
            lock (_gate)
            {
                DesiredState state = new DesiredState();
                foreach (KeyValuePair<string, string> item in _values)
                {
                    if (ReplayItems.IsReplayableValue(item.Key, item.Value))
                        state.Items[item.Key] = item.Value;
                }
                state.SavedUtc = _savedUtc;
                return state;
            }
        }

        public void MarkSaved(string utc)
        {
            lock (_gate) _savedUtc = utc ?? "";
        }

        public Dictionary<string, object> Status()
        {
            lock (_gate)
            {
                Dictionary<string, object> status = new Dictionary<string, object>();
                status["state"] = _state;
                status["error"] = _error;
                status["savedUtc"] = _savedUtc;
                status["startedUtc"] = FormatUtc(_startedUtc);
                status["finishedUtc"] = FormatUtc(_finishedUtc);
                status["total"] = _items.Count;

                int done = 0;
                int failed = 0;
                int pending = 0;
                int attempts = 0;
                ArrayList items = new ArrayList();
                foreach (ReplayItem item in _items)
                {
                    attempts += item.Attempts;
                    if (item.Status == "done" || item.Status == "skipped") done++;
                    else if (item.Status == "failed") failed++;
                    else pending++;

                    Dictionary<string, object> entry = new Dictionary<string, object>();
                    entry["key"] = item.Key;
                    entry["value"] = item.Value;
                    entry["state"] = item.Status;
                    entry["attempts"] = item.Attempts;
                    items.Add(entry);
                }

                status["done"] = done;
                status["failed"] = failed;
                status["pending"] = pending;
                status["attempts"] = attempts;
                status["items"] = items;
                return status;
            }
        }

        private bool WhisperFpsApplicableLocked()
        {
            string mode;
            return _values.TryGetValue("whisperMode", out mode) && mode != "Off";
        }

        private static bool IsKeyboardProfileKey(string key)
        {
            return key == "keyboardColor" || key == "keyboardBrightnessAc" || key == "keyboardBrightnessDc";
        }

        private bool KeyboardProfileApplicableLocked()
        {
            string enabled;
            return _values.TryGetValue("keyboardLedsEnabled", out enabled) && enabled == "true";
        }

        private bool AllSettledLocked()
        {
            foreach (ReplayItem item in _items)
            {
                if (item.Status == "pending" || item.Status == "writing") return false;
            }
            return true;
        }

        private void FinishLocked(DateTime now)
        {
            int failed = 0;
            foreach (ReplayItem item in _items)
            {
                if (item.Status == "failed") failed++;
            }

            _state = failed > 0 ? "partial" : "complete";
            if (failed == 0) _error = "";
            _finishedUtc = now;
            _roundDone = true;
            Write("startup replay " + _state + " items=" + _items.Count.ToString(CultureInfo.InvariantCulture)
                + " failed=" + failed.ToString(CultureInfo.InvariantCulture));
        }

        private static string FormatUtc(DateTime value)
        {
            return value == DateTime.MinValue ? "" : value.ToString("o", CultureInfo.InvariantCulture);
        }

        private void Write(string message)
        {
            if (_log != null) _log.Write(message);
        }
    }
}
