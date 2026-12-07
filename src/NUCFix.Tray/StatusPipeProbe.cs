using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace NUCFix.Tray
{
    internal static class StatusPipeProbe
    {
        private const int ConnectMs = 600;
        private const int ReadMs = 1500;

        // One short connection per popup. A missing or wedged Core must never hold the panel.
        public static TrayDeviceState Query(string pipeName)
        {
            if (!TrayOptions.IsSafePipeName(pipeName)) return null;

            NamedPipeClientStream client = null;
            try
            {
                client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                client.Connect(ConnectMs);
                byte[] request = Encoding.UTF8.GetBytes("{\"op\":\"status\",\"id\":1}\n");
                client.Write(request, 0, request.Length);
                client.Flush();

                string line = ReadLineBounded(client, ReadMs);
                if (line == null) return null;
                TrayDeviceState state = StatusSnapshot.Parse(line);
                return state != null && state.Answered ? state : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (client != null)
                {
                    try { client.Dispose(); } catch { }
                }
            }
        }

        // PipeStream has no read timeout, so the bound comes from the overlapped read.
        private static string ReadLineBounded(Stream stream, int timeoutMs)
        {
            Stopwatch clock = Stopwatch.StartNew();
            MemoryStream buffer = new MemoryStream();
            byte[] one = new byte[1];

            while (true)
            {
                int remaining = timeoutMs - (int)clock.ElapsedMilliseconds;
                if (remaining <= 0) return null;

                IAsyncResult async = stream.BeginRead(one, 0, 1, null, null);
                if (!async.AsyncWaitHandle.WaitOne(remaining)) return null;
                int count;
                try { count = stream.EndRead(async); }
                catch { return null; }
                if (count == 0) return null;
                if (one[0] == (byte)'\n') break;
                buffer.WriteByte(one[0]);
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }
    }
}
