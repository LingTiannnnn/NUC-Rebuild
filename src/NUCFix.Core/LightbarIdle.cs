using System;
using IntelSDK;

namespace NUCFix.Core
{
    // The vendor's lightbar idle actor is the blocked console, so Core performs the timer's
    // action. Unlike the keyboard there is no transient switch: the only way to express "off" is
    // a whole-profile write of Monocolor 0|0|0, which is persistent. The captured side lives in
    // StateCache so the projections keep showing it, every read-modify-write starts from it, and
    // a restart can put it back.
    internal sealed class LightbarIdle
    {
        private const int ConfirmPollMs = 100;
        // Shorter than a user write: a whole-profile write already costs the worker about a
        // second, and a keyboard restore queued behind it must not wait out two full seconds.
        private const int ConfirmWindowMs = 600;
        private const int BodyBudgetMs = 2500;
        private const int RetryMs = 1000;

        private readonly StateCache _cache;
        private readonly Func<UniwillClient> _client;
        private readonly Logger _log;

        // First success per direction is the evidence the takeover works; failures stay visible.
        private bool _cutLogged;
        private bool _restoreLogged;
        private string _lastSkip = "";
        private bool _restorePending;
        private DateTime _restorePendingUtc = DateTime.MinValue;

        public LightbarIdle(StateCache cache, Func<UniwillClient> client, Logger log)
        {
            _cache = cache;
            _client = client;
            _log = log;
        }

        // True when the persisted cut changed, so the caller can save the state file.
        public bool Run(bool off)
        {
            return off ? Cut() : Restore();
        }

        // A restore that could not run because the backend is not there is retried until it is.
        public void Tick(bool connected)
        {
            if (!_restorePending || !connected) return;
            if ((DateTime.UtcNow - _restorePendingUtc).TotalMilliseconds < RetryMs) return;
            Restore();
        }

        private bool Cut()
        {
            if (_cache.HasLightbarIdleCut) return false;
            _restorePending = false;

            UniwillClient client = _client();
            if (client == null) { LogOnce("cut: backend unavailable"); return false; }

            bool pluggedIn;
            if (!PowerState.TryIsPluggedIn(out pluggedIn)) { LogOnce("cut: power unknown"); return false; }

            LightbarProfile current;
            try { current = client.ReadLightbarProfile(); }
            catch (Exception ex) { LogOnce("cut: " + ex.GetType().Name); return false; }
            if (current == null || current.AcSetting == null || current.DcSetting == null)
            {
                LogOnce("cut: profile unknown");
                return false;
            }

            LightbarSetting side = pluggedIn ? current.AcSetting : current.DcSetting;
            if (LightbarLighting.IsExtinguished(side))
            {
                LogOnce("cut: side already extinguished");
                return false;
            }

            // Capture before the write: the read-back is the truth and will see black.
            _cache.SetLightbarIdleCut(pluggedIn, side);
            string requested = SideText(LightbarLighting.Monocolor(0, 0, 0));
            WriteResult result = WriteRunner.Run("lightbarIdle", requested,
                delegate { client.ApplyLightbarIdleCut(pluggedIn); },
                delegate { return ReadSide(client, pluggedIn); },
                ConfirmPollMs, ConfirmWindowMs, DateTime.UtcNow.AddMilliseconds(BodyBudgetMs),
                0, "lightbarIdle", null);

            if (!result.Confirmed)
            {
                // The write may or may not have landed; keeping the cut is the safe side, since a
                // later restore writes the captured value back (a no-op when nothing changed).
                _log.Write("idle lightbar cut failed off=True side=" + (pluggedIn ? "ac" : "dc")
                    + " error=" + (result.Error ?? ""));
                return false;
            }

            if (!_cutLogged)
            {
                _cutLogged = true;
                _log.Write("idle lightbar cut off=True side=" + (pluggedIn ? "ac" : "dc")
                    + " color=" + requested + " confirmed=True");
            }
            return true;
        }

        private bool Restore()
        {
            bool cutAc;
            LightbarSetting captured;
            if (!_cache.TryGetLightbarIdleCut(out cutAc, out captured))
            {
                // No cut we own: nothing to write. Keeps the tray's startup reconcile harmless
                // and never resurrects a light the user turned off.
                _restorePending = false;
                return false;
            }

            UniwillClient client = _client();
            if (client == null) { SkipRestore("restore: backend unavailable", true); return false; }

            string requested = SideText(captured);
            WriteResult result = WriteRunner.Run("lightbarIdle", requested,
                delegate { client.ApplyLightbarIdleRestore(); },
                delegate { return ReadSide(client, cutAc); },
                ConfirmPollMs, ConfirmWindowMs, DateTime.UtcNow.AddMilliseconds(BodyBudgetMs),
                0, "lightbarIdle", null);

            if (!result.Confirmed)
            {
                SkipRestore("restore: " + (result.Error ?? "failed"), true);
                return false;
            }

            _cache.ClearLightbarIdleCut();
            _restorePending = false;
            if (!_restoreLogged)
            {
                _restoreLogged = true;
                _log.Write("idle lightbar cut off=False side=" + (cutAc ? "ac" : "dc")
                    + " color=" + requested + " confirmed=True");
            }
            return true;
        }

        private string ReadSide(UniwillClient client, bool ac)
        {
            LightbarProfile profile = client.ReadLightbarProfile();
            if (profile == null || profile.AcSetting == null || profile.DcSetting == null) return "";
            return SideText(ac ? profile.AcSetting : profile.DcSetting);
        }

        private static string SideText(LightbarSetting setting)
        {
            return LightbarLighting.FormatEffect(setting.Effect) + "|"
                + LightbarLighting.FormatLevels(setting);
        }

        private void SkipRestore(string reason, bool retryable)
        {
            _restorePending = retryable;
            if (retryable) _restorePendingUtc = DateTime.UtcNow;
            LogOnce(reason);
        }

        private void LogOnce(string reason)
        {
            if (reason == _lastSkip) return;
            _lastSkip = reason;
            _log.Write("idle lightbar skipped: " + reason);
        }
    }
}