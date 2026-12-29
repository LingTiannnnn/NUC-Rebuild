using System;

namespace NUCFix.Core
{
    // Reconciles passiveCooling after system wake (S3/S4/Modern Standby) when the EC resets
    // without restarting Core or UniwillService.
    internal sealed class PowerResumeController
    {
        public const int SettleWindowMs = 5000;
        public const int MaxAttempts = 3;
        private static readonly int[] BackoffMs = { 1000, 3000 };

        private readonly object _gate = new object();
        private bool _pending;
        private int _generation;
        private int _runningGeneration;
        private int _attempts;
        private DateTime _dueUtc = DateTime.MinValue;

        public bool Pending
        {
            get { lock (_gate) return _pending; }
        }

        public bool NotifyResume(DateTime now)
        {
            lock (_gate)
            {
                bool coalesced = _pending;
                _generation++;
                _pending = true;
                _attempts = 0;
                _dueUtc = now.AddMilliseconds(SettleWindowMs);
                return coalesced;
            }
        }

        public bool TryStart(DateTime now, bool connected, bool replayDone, bool oldConsole, out int generation)
        {
            lock (_gate)
            {
                generation = 0;
                if (!_pending || _runningGeneration != 0 || !connected || !replayDone || oldConsole)
                    return false;
                if (now < _dueUtc) return false;

                _runningGeneration = _generation;
                generation = _generation;
                return true;
            }
        }

        public bool ShouldRun(int generation)
        {
            lock (_gate)
            {
                return _pending && _runningGeneration == generation && _generation == generation;
            }
        }

        public void Complete(int generation, bool succeeded, DateTime now)
        {
            lock (_gate)
            {
                if (_runningGeneration != generation) return;
                _runningGeneration = 0;

                // Superseded by a newer wake event or explicitly cancelled while running.
                if (_generation != generation) return;

                if (succeeded)
                {
                    _pending = false;
                    _attempts = 0;
                    _dueUtc = DateTime.MinValue;
                    return;
                }

                _attempts++;
                if (_attempts >= MaxAttempts)
                {
                    _pending = false;
                    _dueUtc = DateTime.MinValue;
                }
                else
                {
                    _dueUtc = now.AddMilliseconds(
                        BackoffMs[Math.Min(_attempts - 1, BackoffMs.Length - 1)]);
                }
            }
        }

        public void Interrupted(int generation)
        {
            lock (_gate)
            {
                if (_runningGeneration == generation) _runningGeneration = 0;
            }
        }

        public bool Cancel()
        {
            lock (_gate)
            {
                bool had = _pending;
                _generation++;
                _pending = false;
                _attempts = 0;
                _dueUtc = DateTime.MinValue;
                return had;
            }
        }
    }
}
