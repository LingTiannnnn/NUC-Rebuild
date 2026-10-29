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
