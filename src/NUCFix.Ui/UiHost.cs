using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace NUCFix.Ui
{
    // Owns the console window so closing it can either exit or drop the process to a warm
    // standby. A wake signal (tray, or a relaunched exe) rebuilds a fresh window, which walks
    // the normal startup path including a new backend connection.
    internal sealed class UiHost
    {
        private readonly Application _app;
        private readonly string _pipe;
        private readonly int _interval;
        private readonly string _dumpPath;
        private readonly bool _refreshOnce;
        private readonly string _initialPage;
        private readonly string _defaultsPath;
        private readonly List<KeyValuePair<string, string>> _setOnce;

        private MainWindow _window;
        private EventWaitHandle _wake;
        private Thread _wakeThread;
        private volatile bool _stopping;

        internal UiHost(Application app, string pipe, int intervalMs, string dumpPath, bool refreshOnce,
            string initialPage, string defaultsPath, List<KeyValuePair<string, string>> setOnce)
        {
            _app = app;
            _pipe = pipe;
            _interval = intervalMs;
            _dumpPath = dumpPath;
            _refreshOnce = refreshOnce;
            _initialPage = initialPage;
            _defaultsPath = defaultsPath;
            _setOnce = setOnce;
            _app.Exit += delegate { StopResident(); };
        }

        internal void Start()
        {
            ShowWindow();
            _app.Run();
        }

        internal MainWindow Window
        {
            get { return _window; }
        }

        private void ShowWindow()
        {
            MainWindow window = new MainWindow(_pipe, _interval, _dumpPath, _refreshOnce,
                _initialPage, _defaultsPath, _setOnce);
            window.Closed += delegate { OnWindowClosed(); };
            _window = window;
            window.Show();
        }

        private void OnWindowClosed()
        {
            _window = null;
            if (!UiResidency.Enabled)
            {
                _app.Shutdown();
                return;
            }
            EnterResident();
        }

        private void EnterResident()
        {
            // Create the wake event before returning: a relaunch racing the close must find it
            // and signal, not start a second console.
            StartWakeListener();
            _app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
            {
                if (_window != null) return;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                UiResidency.TrimWorkingSet();
                UiResidency.SetThrottled(true);
            }));
        }

        private void StartWakeListener()
        {
            if (_wakeThread != null) return;
            _wake = UiResidency.CreateWakeEvent();
            Thread thread = new Thread(delegate()
            {
                while (!_stopping)
                {
                    if (!_wake.WaitOne(1000)) continue;
                    if (_stopping) return;
                    _app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Wake));
                }
            });
            thread.IsBackground = true;
            thread.Name = "nucfix-ui-wake";
            _wakeThread = thread;
            thread.Start();
        }

        private void Wake()
        {
            if (_stopping) return;
            if (_window != null)
            {
                _window.Activate();
                return;
            }
            UiResidency.SetThrottled(false);
            ShowWindow();
        }

        private void StopResident()
        {
            _stopping = true;
            EventWaitHandle wake = _wake;
            _wake = null;
            // Wake the blocked wait so it observes _stopping; the handle itself is closed by
            // process exit, since disposing it under a waiter races into ObjectDisposedException.
            if (wake == null) return;
            try { wake.Set(); } catch { }
        }
    }
}
