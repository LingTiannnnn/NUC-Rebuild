using System;
using System.ServiceProcess;

namespace NUCFix.Core
{
    internal sealed class CoreService : ServiceBase
    {
        private Engine _engine;

        public CoreService()
        {
            ServiceName = "NUCFixCore";
            CanStop = true;
            CanShutdown = true;
            CanHandleSessionChangeEvent = true;
            CanHandlePowerEvent = true;
        }

        protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
        {
            Engine engine = _engine;
            if (engine != null
                && (powerStatus == PowerBroadcastStatus.ResumeSuspend
                    || powerStatus == PowerBroadcastStatus.ResumeAutomatic))
            {
                engine.NotifyPowerResume(powerStatus.ToString());
            }
            return base.OnPowerEvent(powerStatus);
        }

        protected override void OnSessionChange(SessionChangeDescription change)
        {
            Engine engine = _engine;
            if (engine != null)
            {
                SessionChangeReason reason = change.Reason;
                if (reason == SessionChangeReason.SessionLogon
                    || reason == SessionChangeReason.SessionUnlock
                    || reason == SessionChangeReason.ConsoleConnect
                    || reason == SessionChangeReason.RemoteConnect)
                {
                    engine.EnsureTray(change.SessionId);
                }
            }
            base.OnSessionChange(change);
        }

        protected override void OnStart(string[] args)
        {
            Logger log = new Logger(false);
            _engine = new Engine(CoreConfig.Address, CoreConfig.PipeName, CoreConfig.AutoStartService, log);

            int exitCode;
            if (!_engine.Start(out exitCode))
            {
                _engine = null;
                throw new InvalidOperationException(
                    "NUCFix.Core refused to start, code=" + exitCode + ", see core.log");
            }
        }

        protected override void OnStop()
        {
            if (_engine != null)
            {
                _engine.Stop();
                _engine = null;
            }
        }

        protected override void OnShutdown()
        {
            OnStop();
            base.OnShutdown();
        }
    }
}
