using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace NUCFix.Installer
{
    internal static class ServiceControl
    {
        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SC_MANAGER_CREATE_SERVICE = 0x0002;
        private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const uint SERVICE_START = 0x0010;
        private const uint SERVICE_STOP = 0x0020;
        private const uint SERVICE_DELETE = 0x10000;
        private const uint SERVICE_ALL_ACCESS = 0xF01FF;
        private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
        private const uint SERVICE_AUTO_START = 0x00000002;
        private const uint SERVICE_ERROR_NORMAL = 0x00000001;
        private const uint SERVICE_CONTROL_STOP = 0x00000001;
        private const uint SERVICE_STOPPED = 0x00000001;
        private const uint SERVICE_START_PENDING = 0x00000002;
        private const uint SERVICE_STOP_PENDING = 0x00000003;
        private const uint SERVICE_RUNNING = 0x00000004;
        private const uint SERVICE_CONFIG_DESCRIPTION = 1;
        private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
        private const int ERROR_SERVICE_NOT_ACTIVE = 1062;

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_DESCRIPTION
        {
            public IntPtr lpDescription;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManager(string machineName, string databaseName, uint desiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenService(IntPtr manager, string serviceName, uint desiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateService(IntPtr manager, string serviceName, string displayName,
            uint desiredAccess, uint serviceType, uint startType, uint errorControl,
            string binaryPathName, string loadOrderGroup, IntPtr tagId,
            string dependencies, string serviceStartName, string password);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DeleteService(IntPtr service);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool StartService(IntPtr service, int argumentCount, string[] arguments);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr service, uint control, ref SERVICE_STATUS status);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatus(IntPtr service, ref SERVICE_STATUS status);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ChangeServiceConfig2(IntPtr service, uint infoLevel, ref SERVICE_DESCRIPTION info);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);

        public static void Create(string name, string displayName, string binaryPath, string description)
        {
            IntPtr manager = OpenSCManager(null, null, SC_MANAGER_CONNECT | SC_MANAGER_CREATE_SERVICE);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "open service manager");
            try
            {
                IntPtr service = CreateService(manager, name, displayName, SERVICE_ALL_ACCESS,
                    SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL,
                    binaryPath, null, IntPtr.Zero, null, null, null);
                if (service == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "create service " + name);
                try
                {
                    IntPtr text = Marshal.StringToHGlobalUni(description);
                    try
                    {
                        SERVICE_DESCRIPTION info = new SERVICE_DESCRIPTION();
                        info.lpDescription = text;
                        if (!ChangeServiceConfig2(service, SERVICE_CONFIG_DESCRIPTION, ref info))
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "describe service " + name);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(text);
                    }
                }
                catch
                {
                    IntPtr ignore = service;
                    DeleteService(ignore);
                    throw;
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }
        }

        public static bool Exists(string name)
        {
            IntPtr manager = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "open service manager");
            try
            {
                IntPtr service = OpenService(manager, name, SERVICE_QUERY_STATUS);
                if (service == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ERROR_SERVICE_DOES_NOT_EXIST) return false;
                    throw new Win32Exception(error, "open service " + name);
                }
                CloseServiceHandle(service);
                return true;
            }
            finally
            {
                CloseServiceHandle(manager);
            }
        }

        public static string QueryState(string name)
        {
            IntPtr manager = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "open service manager");
            try
            {
                IntPtr service = OpenService(manager, name, SERVICE_QUERY_STATUS);
                if (service == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ERROR_SERVICE_DOES_NOT_EXIST) return "Missing";
                    throw new Win32Exception(error, "open service " + name);
                }
                try
                {
                    SERVICE_STATUS status = new SERVICE_STATUS();
                    if (!QueryServiceStatus(service, ref status))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "query service " + name);
                    return StateName(status.dwCurrentState);
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }
        }

        public static void Start(string name, int timeoutMs)
        {
            IntPtr manager = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "open service manager");
            try
            {
                IntPtr service = OpenService(manager, name, SERVICE_START | SERVICE_QUERY_STATUS);
                if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "open service " + name);
                try
                {
                    SERVICE_STATUS status = new SERVICE_STATUS();
                    if (!QueryServiceStatus(service, ref status))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "query service " + name);
                    if (status.dwCurrentState == SERVICE_RUNNING) return;
                    if (status.dwCurrentState != SERVICE_START_PENDING)
                    {
                        if (!StartService(service, 0, null))
                        {
                            int error = Marshal.GetLastWin32Error();
                            if (error != 1056) throw new Win32Exception(error, "start service " + name);
                        }
                    }
                    WaitForState(service, name, SERVICE_RUNNING, timeoutMs);
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }
        }

        public static void Stop(string name, int timeoutMs)
        {
            IntPtr manager = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "open service manager");
            try
            {
                IntPtr service = OpenService(manager, name, SERVICE_STOP | SERVICE_QUERY_STATUS);
                if (service == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ERROR_SERVICE_DOES_NOT_EXIST) return;
                    throw new Win32Exception(error, "open service " + name);
                }
                try
                {
                    SERVICE_STATUS status = new SERVICE_STATUS();
                    if (!QueryServiceStatus(service, ref status))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "query service " + name);
                    if (status.dwCurrentState == SERVICE_STOPPED) return;
                    if (status.dwCurrentState != SERVICE_STOP_PENDING)
                    {
                        if (!ControlService(service, SERVICE_CONTROL_STOP, ref status))
                        {
                            int error = Marshal.GetLastWin32Error();
                            if (error != ERROR_SERVICE_NOT_ACTIVE) throw new Win32Exception(error, "stop service " + name);
                        }
                    }
                    WaitForState(service, name, SERVICE_STOPPED, timeoutMs);
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }
        }

        public static void Delete(string name)
        {
            if (!Exists(name)) return;
            Stop(name, 30000);

            IntPtr manager = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "open service manager");
            try
            {
                IntPtr service = OpenService(manager, name, SERVICE_DELETE);
                if (service == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ERROR_SERVICE_DOES_NOT_EXIST) return;
                    throw new Win32Exception(error, "open service " + name);
                }
                try
                {
                    if (!DeleteService(service))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != ERROR_SERVICE_DOES_NOT_EXIST)
                            throw new Win32Exception(error, "delete service " + name);
                    }
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }

            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                if (!Exists(name)) return;
                Thread.Sleep(200);
            }
            throw new TimeoutException("service did not disappear: " + name);
        }

        private static void WaitForState(IntPtr service, string name, uint expected, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                SERVICE_STATUS status = new SERVICE_STATUS();
                if (!QueryServiceStatus(service, ref status))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "query service " + name);
                if (status.dwCurrentState == expected) return;
                if (expected == SERVICE_RUNNING && status.dwCurrentState == SERVICE_STOPPED)
                    throw new InvalidOperationException("service stopped while starting: " + name);
                Thread.Sleep(200);
            }
            throw new TimeoutException("service " + name + " did not reach " + StateName(expected));
        }

        private static string StateName(uint state)
        {
            if (state == SERVICE_STOPPED) return "Stopped";
            if (state == SERVICE_START_PENDING) return "StartPending";
            if (state == SERVICE_STOP_PENDING) return "StopPending";
            if (state == SERVICE_RUNNING) return "Running";
            return "State" + state;
        }
    }
}
