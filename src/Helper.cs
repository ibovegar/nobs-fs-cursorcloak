// The helper: the one part that runs with admin rights, because turning a mouse off and on
// (Device Manager's Disable / Enable) needs them. The app itself never runs elevated.
//
// Set up once, from the window (one UAC prompt): `--install-helper <user SID>` copies this exe
// to %ProgramFiles%\Nobs CursorCloak Helper (only admins can change it there, so the task can't
// be used to run anything else with admin rights) and registers a scheduled task that runs it
// with the user's admin rights, on demand only (no trigger). The app starts it with
// `schtasks /run`, which needs no prompt, and talks to it over a named pipe only this user can
// open. It does nothing but turn the HID mice off and on.
//
// Never leaves the pilot without a mouse: when the app goes away (exit, crash), the pipe
// closes and the helper turns the mice back on and exits. The mice it turned off are written
// down first, so a helper that was killed turns them back on at its next start. Windows turns
// them on at a restart anyway (the disable doesn't persist).
//
// Protocol (lines of UTF-8): "hello" → "ok <protocol> <version>", "off" → "ok <mice turned off>",
// "on" → "ok", "quit" → "ok" and the helper exits; failures answer "error <why>". A line over
// 32 bytes isn't the app: the helper answers an error and hangs up.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace NobsCursorCloak
{
    internal static class HelperSetup
    {
        public const string TaskName = "Nobs CursorCloak Helper";
        public const string ExeName = "Nobs CursorCloak Helper.exe";
        /// <summary>Bump only with a change the older side can't follow (an old helper keeps working).</summary>
        public const int Protocol = 1;

        public static string Dir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Nobs CursorCloak Helper");
            }
        }

        public static string Exe { get { return Path.Combine(Dir, ExeName); } }

        /// <summary>The mice the helper turned off, one instance id per line (written before it does).</summary>
        public static string StateFile { get { return Path.Combine(Dir, "mice-turned-off.txt"); } }

        public static string PipeName(string sid)
        {
            return "NobsCursorCloak.Helper." + sid;
        }

        public static string UserSid
        {
            get
            {
                using (var identity = WindowsIdentity.GetCurrent()) return identity.User.Value;
            }
        }

        /// <summary>The task is registered (the setup was done). Runs schtasks: not on a hot path.</summary>
        public static bool TaskExists()
        {
            return Schtasks("/query /tn \"" + TaskName + "\"") == 0;
        }

        /// <summary>Starts the helper (no prompt: the task has the rights).</summary>
        public static bool StartTask()
        {
            return Schtasks("/run /tn \"" + TaskName + "\"") == 0;
        }

        private static int Schtasks(string arguments)
        {
            try
            {
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments);
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                using (var process = Process.Start(info))
                {
                    process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd().Trim();
                    if (!process.WaitForExit(15000)) return -1;
                    if (process.ExitCode != 0 && error.Length > 0 && !arguments.StartsWith("/query") &&
                        !arguments.StartsWith("/end"))
                    {
                        Log.Line("schtasks " + arguments + ": " + error);
                    }
                    return process.ExitCode;
                }
            }
            catch (Exception e)
            {
                Log.Line("schtasks failed: " + e.Message);
                return -1;
            }
        }

        /// <summary>
        /// From the app: runs this exe elevated with the arguments (a UAC prompt) and waits.
        /// Returns null, or why it didn't work ("cancelled" when the prompt was declined).
        /// </summary>
        public static string RunElevated(string arguments)
        {
            try
            {
                var info = new ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath, arguments);
                info.UseShellExecute = true;
                info.Verb = "runas";
                using (var process = Process.Start(info))
                {
                    process.WaitForExit();
                    return process.ExitCode == 0 ? null : "failed (exit " + process.ExitCode + "), see the log";
                }
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                return e.NativeErrorCode == 1223 ? "cancelled" : e.Message;
            }
            catch (Exception e)
            {
                return e.Message;
            }
        }

        /// <summary>Elevated: copies the exe to the helper's folder and registers the task.</summary>
        public static int Install(string sid)
        {
            try
            {
                sid = new SecurityIdentifier(sid).Value;
                StopRunningHelpers();
                Directory.CreateDirectory(Dir);
                string source = System.Windows.Forms.Application.ExecutablePath;
                File.Copy(source, Exe, true);
                if (File.Exists(source + ".config")) File.Copy(source + ".config", Exe + ".config", true);

                string xml = Path.Combine(Dir, "task.xml");
                File.WriteAllText(xml, TaskXml(sid), Encoding.Unicode);
                int result = Schtasks("/create /tn \"" + TaskName + "\" /xml \"" + xml + "\" /f");
                File.Delete(xml);
                Log.Line(result == 0 ? "Helper set up in " + Dir : "Could not register the helper task");
                return result == 0 ? 0 : 2;
            }
            catch (Exception e)
            {
                Log.Line("Helper setup failed: " + e.Message);
                return 1;
            }
        }

        /// <summary>Elevated: turns the mice back on, removes the task and the helper's folder.</summary>
        public static int Remove()
        {
            StopRunningHelpers();
            HelperServer.TurnOnRecorded();
            int result = Schtasks("/delete /tn \"" + TaskName + "\" /f");
            try
            {
                if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
            }
            catch (Exception e)
            {
                Log.Line("Could not delete " + Dir + ": " + e.Message);
            }
            Log.Line("Helper removed");
            return result == 0 || !Directory.Exists(Dir) ? 0 : 1;
        }

        /// <summary>The uninstaller: removes the helper if it was set up (then with a UAC prompt).</summary>
        public static int RemoveIfInstalled()
        {
            if (!TaskExists() && !Directory.Exists(Dir)) return 0;
            string error = RunElevated("--remove-helper");
            if (error != null) Log.Line("Helper not removed: " + error);
            return error == null ? 0 : 1;
        }

        private static void StopRunningHelpers()
        {
            Schtasks("/end /tn \"" + TaskName + "\"");
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch
                {
                    // Already gone.
                }
                process.Dispose();
            }
        }

        private static string TaskXml(string sid)
        {
            string exe = System.Security.SecurityElement.Escape(Exe);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                   "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                   "  <RegistrationInfo>\r\n" +
                   "    <Author>Nobs CursorCloak</Author>\r\n" +
                   "    <Description>Turns the mouse off and on for Nobs CursorCloak, while MSFS is in front. Started by the app; does nothing else.</Description>\r\n" +
                   // Admins and the system may change it; the user may only read and run it.
                   "    <SecurityDescriptor>D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;" + sid + ")</SecurityDescriptor>\r\n" +
                   "  </RegistrationInfo>\r\n" +
                   "  <Principals>\r\n" +
                   "    <Principal id=\"Author\">\r\n" +
                   "      <UserId>" + sid + "</UserId>\r\n" +
                   "      <LogonType>InteractiveToken</LogonType>\r\n" +
                   "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                   "    </Principal>\r\n" +
                   "  </Principals>\r\n" +
                   "  <Settings>\r\n" +
                   "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                   "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                   "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                   "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                   "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                   "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                   "    <IdleSettings>\r\n" +
                   "      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n" +
                   "      <RestartOnIdle>false</RestartOnIdle>\r\n" +
                   "    </IdleSettings>\r\n" +
                   "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                   "    <Enabled>true</Enabled>\r\n" +
                   "    <Hidden>false</Hidden>\r\n" +
                   "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                   "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                   "    <Priority>5</Priority>\r\n" +
                   "  </Settings>\r\n" +
                   "  <Actions Context=\"Author\">\r\n" +
                   "    <Exec>\r\n" +
                   "      <Command>\"" + exe + "\"</Command>\r\n" +
                   "      <Arguments>--helper " + sid + "</Arguments>\r\n" +
                   "    </Exec>\r\n" +
                   "  </Actions>\r\n" +
                   "</Task>\r\n";
        }
    }

    /// <summary>`--helper <SID>`: the elevated side (started by the task).</summary>
    internal static class HelperServer
    {
        /// <summary>Exits when the app hasn't connected this soon after the start.</summary>
        private const int ConnectWaitMs = 30000;
        /// <summary>The longest command ("hello", "quit" and a line end fit with room to spare).</summary>
        private const int MaxCommandBytes = 32;

        public static int Run(string sid)
        {
            Log.Line("Helper: start");
            TurnOnRecorded();
            NamedPipeServerStream pipe;
            try
            {
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sid), PipeAccessRights.ReadWrite,
                    AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Allow));
                pipe = new NamedPipeServerStream(HelperSetup.PipeName(sid), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1024, 1024, security);
            }
            catch (Exception e)
            {
                // Another helper already serves the app.
                Log.Line("Helper: not started (" + e.Message + ")");
                return 0;
            }

            using (pipe)
            {
                var waiting = pipe.BeginWaitForConnection(null, null);
                if (!waiting.AsyncWaitHandle.WaitOne(ConnectWaitMs))
                {
                    Log.Line("Helper: the app didn't connect");
                    return 0;
                }
                pipe.EndWaitForConnection(waiting);
                Serve(pipe);
            }
            TurnOnRecorded();
            Log.Line("Helper: exit");
            return 0;
        }

        private static void Serve(Stream pipe)
        {
            var writer = new StreamWriter(pipe, new UTF8Encoding(false));
            writer.AutoFlush = true;
            try
            {
                string line;
                bool tooLong;
                while ((line = ReadCommand(pipe, out tooLong)) != null)
                {
                    if (tooLong)
                    {
                        // Not the app: hang up (the mice come back on as the helper exits).
                        Log.Line("Helper: a command over " + MaxCommandBytes + " bytes, closing");
                        writer.WriteLine("error command too long");
                        return;
                    }
                    string command = line.Trim();
                    if (command == "hello") writer.WriteLine("ok " + HelperSetup.Protocol + " " + BuildInfo.Version);
                    else if (command == "off") writer.WriteLine(TurnOff());
                    else if (command == "on") writer.WriteLine(TurnOnRecorded());
                    else if (command == "quit")
                    {
                        writer.WriteLine("ok");
                        return;
                    }
                    else writer.WriteLine("error unknown command");
                }
            }
            catch (IOException)
            {
                // The app went away.
            }
        }

        /// <summary>
        /// One command line, read a byte at a time into a buffer of fixed size: an elevated
        /// process never holds more of what another program sends than this. Null at the end
        /// of the stream; tooLong when a line doesn't fit (the rest is not read).
        /// </summary>
        internal static string ReadCommand(Stream pipe, out bool tooLong)
        {
            var bytes = new byte[MaxCommandBytes];
            int count = 0;
            tooLong = false;
            while (true)
            {
                int b = pipe.ReadByte();
                if (b < 0) return count > 0 ? Encoding.ASCII.GetString(bytes, 0, count) : null;
                if (b == '\n') return Encoding.ASCII.GetString(bytes, 0, count);
                if (count == bytes.Length)
                {
                    tooLong = true;
                    return "";
                }
                bytes[count++] = (byte)b;
            }
        }

        /// <summary>Turns off every HID mouse that is on, writing each down first.</summary>
        private static string TurnOff()
        {
            var turnedOff = new List<string>(ReadRecorded());
            string lastError = null;
            int count = 0;
            foreach (string id in MouseDevices.HidMice())
            {
                if (MouseDevices.IsDisabled(id)) continue;
                if (!turnedOff.Contains(id))
                {
                    turnedOff.Add(id);
                    WriteRecorded(turnedOff);
                }
                string error = MouseDevices.Disable(id);
                if (error == null) count++;
                else
                {
                    lastError = error;
                    Log.Line("Helper: could not turn off " + id + ": " + error);
                }
            }
            if (count == 0 && lastError != null) return "error " + lastError;
            return "ok " + count;
        }

        /// <summary>Turns on the mice the helper turned off (also after it was killed).</summary>
        public static string TurnOnRecorded()
        {
            string lastError = null;
            foreach (string id in ReadRecorded())
            {
                string error = MouseDevices.Enable(id);
                if (error != null)
                {
                    lastError = error;
                    Log.Line("Helper: could not turn on " + id + ": " + error);
                }
            }
            try
            {
                if (File.Exists(HelperSetup.StateFile)) File.Delete(HelperSetup.StateFile);
            }
            catch (Exception e)
            {
                Log.Line("Helper: " + e.Message);
            }
            return lastError == null ? "ok" : "error " + lastError;
        }

        private static string[] ReadRecorded()
        {
            try
            {
                if (!File.Exists(HelperSetup.StateFile)) return new string[0];
                var ids = new List<string>();
                foreach (string line in File.ReadAllLines(HelperSetup.StateFile))
                {
                    string id = line.Trim();
                    if (id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)) ids.Add(id);
                }
                return ids.ToArray();
            }
            catch (Exception e)
            {
                Log.Line("Helper: " + e.Message);
                return new string[0];
            }
        }

        private static void WriteRecorded(List<string> ids)
        {
            File.WriteAllLines(HelperSetup.StateFile, ids.ToArray());
        }
    }

    /// <summary>The helper's states, as the window and the API show them.</summary>
    internal static class HelperStates
    {
        /// <summary>Not needed (the mouse is never turned off).</summary>
        public const string Unused = "unused";
        /// <summary>The one-time admin setup hasn't been done.</summary>
        public const string Missing = "missing";
        public const string Starting = "starting";
        public const string Ready = "ready";
        public const string Failed = "failed";
    }

    /// <summary>
    /// The app's side: keeps the helper running while it is needed and brings the mouse to the
    /// state asked for. Works on its own thread, so asking never waits (the hook thread asks).
    /// </summary>
    internal sealed class HelperClient : IDisposable
    {
        private const int ConnectTimeoutMs = 8000;
        private const int RetryMs = 15000;

        private readonly string sid = HelperSetup.UserSid;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private Thread thread;
        private volatile bool disposed;
        private volatile bool wanted;
        private volatile bool wantOff;
        private volatile bool isOff;
        private volatile bool recheck;
        private volatile bool checkInstalled = true;
        private volatile bool installed;
        /// <summary>A mouse may still be off from a helper that was killed: start it once to clean up.</summary>
        private volatile bool cleanup;
        private volatile string state = HelperStates.Unused;
        private volatile string helperVersion = "";
        private volatile string lastError;

        /// <summary>Raised on the helper's thread when the state or the mouse changed.</summary>
        public event Action Changed;

        public string State { get { return state; } }
        public bool Ready { get { return state == HelperStates.Ready; } }
        /// <summary>The setup was done (the task exists), whether or not the helper runs.</summary>
        public bool Installed { get { return installed; } }
        /// <summary>The mouse is off (the helper confirmed it).</summary>
        public bool MouseIsOff { get { return isOff; } }
        public string HelperVersion { get { return helperVersion; } }
        public string LastError { get { return lastError; } }

        public void Start()
        {
            cleanup = File.Exists(HelperSetup.StateFile);
            thread = new Thread(Run);
            thread.Name = "CursorCloak helper client";
            thread.IsBackground = true;
            thread.Start();
        }

        /// <summary>The feature is on: keep the helper running (and ready to answer at once).</summary>
        public void Use(bool on)
        {
            if (wanted == on) return;
            wanted = on;
            wake.Set();
        }

        public void SetMouseOff(bool off)
        {
            if (wantOff == off) return;
            wantOff = off;
            wake.Set();
        }

        /// <summary>After the setup: look for the task again now.</summary>
        public void Recheck()
        {
            checkInstalled = true;
            recheck = true;
            wake.Set();
        }

        private void Run()
        {
            NamedPipeClientStream pipe = null;
            StreamReader reader = null;
            StreamWriter writer = null;
            int retryAt = Environment.TickCount;
            bool failedOff = false;
            bool lastWantOff = false;

            while (!disposed)
            {
                if (checkInstalled)
                {
                    checkInstalled = false;
                    installed = HelperSetup.TaskExists();
                    if (!installed && pipe != null) Close(ref pipe, writer);
                    Raise();
                }
                bool needed = wanted || isOff || cleanup;
                int waitMs = Timeout.Infinite;
                try
                {
                    if (!needed)
                    {
                        if (pipe != null)
                        {
                            Close(ref pipe, writer);
                            SetState(HelperStates.Unused);
                        }
                        else if (state != HelperStates.Unused) SetState(HelperStates.Unused);
                    }
                    else if (pipe == null)
                    {
                        int untilRetry = unchecked(retryAt - Environment.TickCount);
                        if (recheck || untilRetry <= 0)
                        {
                            recheck = false;
                            pipe = Connect(out reader, out writer);
                            // Not set up: wait for the setup (Recheck) rather than asking again.
                            if (pipe == null) retryAt = Environment.TickCount + (installed ? RetryMs : 600000);
                            else
                            {
                                cleanup = false;
                                failedOff = false;
                            }
                            continue;
                        }
                        waitMs = untilRetry;
                    }
                    else
                    {
                        bool off = wanted && wantOff;
                        if (off != lastWantOff) failedOff = false;
                        lastWantOff = off;
                        if (off != isOff && !(off && failedOff))
                        {
                            writer.WriteLine(off ? "off" : "on");
                            string answer = reader.ReadLine();
                            if (answer == null) throw new IOException("the helper went away");
                            if (answer.StartsWith("ok"))
                            {
                                isOff = off;
                                lastError = null;
                                Log.Line(off ? "Mouse turned off (" + answer.Substring(2).Trim() + ")" : "Mouse turned on");
                            }
                            else
                            {
                                lastError = answer;
                                Log.Line("The helper could not turn the mouse " + (off ? "off: " : "on: ") + answer);
                                if (off) failedOff = true;
                            }
                            Raise();
                            continue;
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.Line("Helper connection lost: " + e.Message);
                    Close(ref pipe, null);
                    // The helper turns the mouse on when it goes away (or at its next start).
                    isOff = false;
                    SetState(HelperStates.Starting);
                    retryAt = Environment.TickCount + 1000;
                    continue;
                }
                wake.WaitOne(waitMs);
            }
            if (pipe != null) Close(ref pipe, writer);
        }

        private NamedPipeClientStream Connect(out StreamReader reader, out StreamWriter writer)
        {
            reader = null;
            writer = null;
            installed = HelperSetup.TaskExists();
            if (!installed)
            {
                SetState(HelperStates.Missing);
                return null;
            }
            SetState(HelperStates.Starting);
            var pipe = new NamedPipeClientStream(".", HelperSetup.PipeName(sid), PipeDirection.InOut);
            try
            {
                // It may run already (the app restarted within its wait): try it first.
                if (!TryConnect(pipe, 300))
                {
                    if (!HelperSetup.StartTask()) throw new IOException("the task didn't start");
                    if (!TryConnect(pipe, ConnectTimeoutMs)) throw new IOException("the helper didn't answer");
                }
                var encoding = new UTF8Encoding(false);
                reader = new StreamReader(pipe, encoding);
                writer = new StreamWriter(pipe, encoding);
                writer.AutoFlush = true;
                writer.WriteLine("hello");
                string answer = reader.ReadLine() ?? "";
                string[] parts = answer.Split(' ');
                if (parts.Length < 2 || parts[0] != "ok") throw new IOException("unexpected answer: " + answer);
                if (parts[1] != HelperSetup.Protocol.ToString()) throw new IOException("the helper is too old: set it up again");
                helperVersion = parts.Length > 2 ? parts[2] : "";
                lastError = null;
                Log.Line("Helper " + helperVersion + " connected");
                SetState(HelperStates.Ready);
                return pipe;
            }
            catch (Exception e)
            {
                lastError = e.Message;
                Log.Line("Helper: " + e.Message);
                pipe.Dispose();
                SetState(HelperStates.Failed);
                return null;
            }
        }

        private static bool TryConnect(NamedPipeClientStream pipe, int timeoutMs)
        {
            try
            {
                pipe.Connect(timeoutMs);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        private void Close(ref NamedPipeClientStream pipe, StreamWriter writer)
        {
            try
            {
                if (writer != null) writer.WriteLine("quit");
            }
            catch
            {
                // Gone already.
            }
            try { pipe.Dispose(); } catch { }
            pipe = null;
            isOff = false;
            Raise();
        }

        private void SetState(string next)
        {
            if (state == next) return;
            state = next;
            Raise();
        }

        private void Raise()
        {
            var handler = Changed;
            if (handler != null) handler();
        }

        public void Dispose()
        {
            disposed = true;
            wake.Set();
            if (thread != null) thread.Join(3000);
        }
    }
}
