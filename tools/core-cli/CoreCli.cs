using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Web.Script.Serialization;

internal static class Program
{
    private const string DefaultPipe = "NUCFix.Core.v1";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length < 1)
        {
            Console.WriteLine("usage: CoreCli <status|refresh|watch|watchcancel|stall|busy|ping|set> [pipe] [seconds]");
            Console.WriteLine("       CoreCli set <item> <value> [pipe]");
            return 2;
        }

        string op = args[0];

        if (op == "set")
        {
            if (args.Length < 3)
            {
                Console.WriteLine("usage: CoreCli set <item> <value> [pipe]");
                return 2;
            }
            string setPipe = args.Length > 3 ? args[3] : DefaultPipe;
            return Set(setPipe, args[1], args[2]);
        }

        string pipe = args.Length > 1 ? args[1] : DefaultPipe;

        if (op == "busy") return Busy(pipe);
        if (op == "watch")
        {
            int seconds = args.Length > 2 ? ParseSeconds(args[2], 5) : 5;
            return Watch(pipe, seconds);
        }
        if (op == "watchcancel") return WatchCancel(pipe);
        if (op == "stall")
        {
            int stallSeconds = args.Length > 2 ? ParseSeconds(args[2], 20) : 20;
            return Stall(pipe, stallSeconds);
        }

        try
        {
            using (NamedPipeClientStream client = Connect(pipe))
            using (StreamReader reader = new StreamReader(client, new UTF8Encoding(false)))
            using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false)))
            {
                writer.AutoFlush = true;
                writer.WriteLine("{\"op\":\"" + op + "\"}");
                string line = reader.ReadLine();
                if (line == null)
                {
                    Console.WriteLine("no response");
                    return 2;
                }
                Console.WriteLine(line);
                return Summarize(line);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }

    private static int Busy(string pipe)
    {
        try
        {
            using (NamedPipeClientStream first = Connect(pipe))
            using (StreamReader r1 = new StreamReader(first, new UTF8Encoding(false)))
            using (StreamWriter w1 = new StreamWriter(first, new UTF8Encoding(false)))
            {
                w1.AutoFlush = true;
                w1.WriteLine("{\"op\":\"ping\"}");
                string pong = r1.ReadLine();
                Console.WriteLine("first  : " + pong);

                Console.WriteLine("second : connecting");
                using (NamedPipeClientStream second = Connect(pipe))
                using (StreamReader r2 = new StreamReader(second, new UTF8Encoding(false)))
                using (StreamWriter w2 = new StreamWriter(second, new UTF8Encoding(false)))
                {
                    w2.AutoFlush = true;
                    w2.WriteLine("{\"op\":\"status\"}");
                    string busy = r2.ReadLine();
                    Console.WriteLine("second : " + busy);
                    bool rejected = busy != null && busy.IndexOf("busy", StringComparison.OrdinalIgnoreCase) >= 0;
                    Console.WriteLine("result : " + (rejected ? "REJECTED (ok)" : "ACCEPTED (fail)"));
                    return rejected ? 0 : 1;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }

    // Connects, subscribes to a fast snapshot stream and then stops reading entirely, so the
    // server's pipe buffer fills and its writer stalls. Then cancels without draining first.
    // The client buffer is kept small so the stall happens after a few seconds, not minutes.
    private static int Stall(string pipe, int seconds)
    {
        try
        {
            using (NamedPipeClientStream client = Connect(pipe))
            using (StreamReader reader = new StreamReader(client, new UTF8Encoding(false)))
            using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false)))
            {
                writer.AutoFlush = true;
                writer.WriteLine("{\"op\":\"watch\",\"intervalMs\":200}");

                string first = reader.ReadLine();
                if (first == null) { Console.WriteLine("no start event"); return 1; }
                Console.WriteLine("stalled " + seconds + "s without reading");

                System.Threading.Thread.Sleep(seconds * 1000);

                writer.WriteLine("{\"op\":\"cancel\"}");

                // Keep not reading: the server must end this session instead of waiting for a
                // reader that never drains.
                System.Threading.Thread.Sleep(4000);

                int lines = 0;
                bool stopped = false;
                bool eof = false;
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline)
                {
                    string line = reader.ReadLine();
                    if (line == null) { eof = true; break; }
                    lines++;
                    if (line.IndexOf("\"event\":\"stopped\"", StringComparison.Ordinal) >= 0) stopped = true;
                }

                Console.WriteLine("after cancel: lines=" + lines + " stopped=" + stopped + " eof=" + eof);
                return 0;
            }
        }
        catch (IOException)
        {
            Console.WriteLine("connection closed by core");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }

    private static int WatchCancel(string pipe)
    {
        try
        {
            using (NamedPipeClientStream client = Connect(pipe))
            using (StreamReader reader = new StreamReader(client, new UTF8Encoding(false)))
            using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false)))
            {
                writer.AutoFlush = true;
                writer.WriteLine("{\"op\":\"watch\",\"intervalMs\":300}");

                int snapshots = 0;
                while (snapshots < 3)
                {
                    string line = reader.ReadLine();
                    if (line == null) { Console.WriteLine("watch ended early"); return 1; }
                    if (line.IndexOf("\"event\":\"snapshot\"", StringComparison.Ordinal) >= 0) snapshots++;
                }
                Console.WriteLine("snapshots before cancel: " + snapshots);

                writer.WriteLine("{\"op\":\"cancel\"}");
                string stopped = null;
                for (int i = 0; i < 20; i++)
                {
                    string line = reader.ReadLine();
                    if (line == null) { Console.WriteLine("connection closed after cancel"); return 1; }
                    if (line.IndexOf("\"event\":\"stopped\"", StringComparison.Ordinal) >= 0) { stopped = line; break; }
                }
                if (stopped == null) { Console.WriteLine("no stopped event"); return 1; }
                Console.WriteLine("stopped: " + stopped);

                writer.WriteLine("{\"op\":\"status\"}");
                string reply = null;
                for (int i = 0; i < 20; i++)
                {
                    string line = reader.ReadLine();
                    if (line == null) { Console.WriteLine("connection closed before status"); return 1; }
                    if (line.IndexOf("\"snapshot\":{", StringComparison.Ordinal) >= 0) { reply = line; break; }
                }
                if (reply == null) { Console.WriteLine("no status reply after cancel"); return 1; }
                Console.WriteLine("status after cancel: ok");
                Summarize(reply);
                return 0;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }

    private static int Watch(string pipe, int seconds)
    {
        int snapshots = 0;
        try
        {
            using (NamedPipeClientStream client = Connect(pipe))
            using (StreamReader reader = new StreamReader(client, new UTF8Encoding(false)))
            using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false)))
            {
                writer.AutoFlush = true;
                writer.WriteLine("{\"op\":\"watch\",\"intervalMs\":1000,\"seconds\":" + seconds + "}");
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.IndexOf("\"event\":\"stopped\"", StringComparison.Ordinal) >= 0)
                    {
                        Console.WriteLine(line);
                        break;
                    }
                    if (line.IndexOf("\"event\":\"snapshot\"", StringComparison.Ordinal) >= 0)
                    {
                        snapshots++;
                        Dictionary<string, object> parsed =
                            (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(line);
                        Dictionary<string, object> s = (Dictionary<string, object>)parsed["snapshot"];
                        Console.WriteLine("snapshot #" + snapshots +
                            " connected=" + s["connected"] +
                            " pid=" + s["servicePid"] +
                            " reconnects=" + s["reconnectCount"] +
                            " profile=" + s["profile"] +
                            " notifications=" + s["notifications"] +
                            " metrics=" + ((Dictionary<string, object>)s["metrics"]).Count);
                    }
                    else
                    {
                        Console.WriteLine(line);
                    }
                }
            }
        }
        catch (IOException)
        {
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }

        Console.WriteLine("snapshots=" + snapshots);
        return snapshots > 0 ? 0 : 1;
    }

    private static int Set(string pipe, string item, string value)
    {
        try
        {
            using (NamedPipeClientStream client = Connect(pipe))
            using (StreamReader reader = new StreamReader(client, new UTF8Encoding(false)))
            using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false)))
            {
                writer.AutoFlush = true;

                Dictionary<string, object> request = new Dictionary<string, object>();
                request["op"] = "set";
                request["item"] = item;
                request["value"] = Value(value);
                writer.WriteLine(new JavaScriptSerializer().Serialize(request));

                string line = reader.ReadLine();
                if (line == null)
                {
                    Console.WriteLine("no response");
                    return 2;
                }
                Console.WriteLine(line);

                Dictionary<string, object> response =
                    new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
                if (response == null) return 1;

                object ok;
                object confirmed;
                response.TryGetValue("ok", out ok);
                response.TryGetValue("confirmed", out confirmed);
                bool okFlag = ok is bool && (bool)ok;
                bool confirmedFlag = confirmed is bool && (bool)confirmed;
                return okFlag && confirmedFlag ? 0 : 1;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }

    private static object Value(string text)
    {
        bool parsed;
        if (bool.TryParse(text, out parsed)) return parsed;
        return text;
    }

    private static int Summarize(string line)
    {
        try
        {
            Dictionary<string, object> parsed =
                (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(line);
            object ok;
            parsed.TryGetValue("ok", out ok);
            if (!Convert.ToBoolean(ok)) return 1;

            object snapshot;
            if (parsed.TryGetValue("snapshot", out snapshot))
            {
                Dictionary<string, object> s = (Dictionary<string, object>)snapshot;
                Console.WriteLine("connected=" + s["connected"] + " pid=" + s["servicePid"] +
                    " reconnects=" + s["reconnectCount"] + " profile=" + s["profile"] +
                    " charge=" + s["batteryCharge"] + " notifications=" + s["notifications"] +
                    " metrics=" + ((Dictionary<string, object>)s["metrics"]).Count);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("parse fail " + ex.GetType().Name);
            return 2;
        }
    }

    private static NamedPipeClientStream Connect(string pipe)
    {
        NamedPipeClientStream client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
        client.Connect(5000);
        return client;
    }

    private static int ParseSeconds(string text, int fallback)
    {
        int value;
        return int.TryParse(text, out value) && value >= 0 ? value : fallback;
    }
}
