using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NUCFix.Installer
{
    internal static class PipeProbe
    {
        private const int ReadTimeoutMs = 3000;

        // PipeStream.CanTimeout is false and ReadTimeout throws, so ReadLine has no timeout of
        // its own. A worker read plus a bounded Join caps the caller's wait; the using blocks
        // then dispose the pipe and end the session, leaving the reader as a background thread.
        // Same shape as PipeServer.StopWatch.
        private static string ReadLine(StreamReader reader, int timeoutMs)
        {
            string line = null;
            Exception failure = null;
            Thread worker = new Thread(delegate()
            {
                try { line = reader.ReadLine(); }
                catch (Exception ex) { failure = ex; }
            });
            worker.IsBackground = true;
            worker.Start();
            if (!worker.Join(timeoutMs))
                throw new TimeoutException("core pipe did not answer within " + timeoutMs + "ms");
            if (failure != null) throw failure;
            return line;
        }

        public static Dictionary<string, object> WaitConnected(string pipeName, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            string lastError = "not attempted";
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                    {
                        pipe.Connect(2000);
                        using (StreamReader reader = new StreamReader(pipe, new UTF8Encoding(false)))
                        using (StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(false)))
                        {
                            writer.AutoFlush = true;
                            writer.WriteLine("{\"op\":\"status\",\"id\":1}");
                            string line = ReadLine(reader, ReadTimeoutMs);
                            if (line == null) throw new IOException("empty response");

                            Dictionary<string, object> response =
                                new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
                            if (response == null || !Convert.ToBoolean(response["ok"]))
                                throw new IOException("status rejected");
                            Dictionary<string, object> snapshot = response["snapshot"] as Dictionary<string, object>;
                            if (snapshot != null && Convert.ToBoolean(snapshot["connected"]))
                                return snapshot;
                            lastError = "core not connected to the vendor service";
                        }
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex.GetType().Name + ": " + ex.Message;
                }
                Thread.Sleep(500);
            }
            throw new TimeoutException("core pipe did not become connected: " + lastError);
        }

        public static bool TryRead(string pipeName, out Dictionary<string, object> snapshot)
        {
            snapshot = null;
            try
            {
                using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                {
                    pipe.Connect(2000);
                    using (StreamReader reader = new StreamReader(pipe, new UTF8Encoding(false)))
                    using (StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(false)))
                    {
                        writer.AutoFlush = true;
                        writer.WriteLine("{\"op\":\"status\",\"id\":1}");
                        string line = ReadLine(reader, ReadTimeoutMs);
                        if (line == null) return false;
                        Dictionary<string, object> response =
                            new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
                        if (response == null || !Convert.ToBoolean(response["ok"])) return false;
                        snapshot = response["snapshot"] as Dictionary<string, object>;
                        return snapshot != null;
                    }
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
