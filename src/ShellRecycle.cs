using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

internal sealed partial class ShuanglingDesktop
{
    private const string ShellVerb = @"Software\Classes\*\shell\Shuangling.Recycle";
    private const string ShellRecycleArgument = "--recycle-file";
    private const int ShellMaxPathBytes = 65534;
    private static readonly Encoding ShellPathEncoding = new UnicodeEncoding(false, false, true);

    private static void RunPetWithShell(string[] args)
    {
        if (args.Length == 1 && (args[0] == "--register-shell-recycle" || args[0] == "--unregister-shell-recycle"))
        {
            Environment.ExitCode = SetShellVerb(args[0] == "--register-shell-recycle") ? 0 : 1;
            return;
        }
        string path = null;
        if (args.Length > 0 && args[0] == ShellRecycleArgument)
        {
            if (args.Length != 2 || !ShellPathAllowed(args[1]) || !ShellVerbEnabled())
            {
                ReportShellFailure("文件不存在，或文件右键菜单尚未启用。");
                return;
            }
            path = args[1];
        }

        bool created;
        using (var instance = new Mutex(true, @"Local\ShuanglingDesktopPet", out created))
        {
            if (!created)
            {
                if (path != null && !SendShellFile(path))
                    ReportShellFailure("桌宠未确认接收这个文件，请查看回收站和桌宠状态。");
                return;
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var pet = new ShuanglingDesktop();
            bool login = Array.IndexOf(args, "--login") >= 0;
            pet.Loaded += delegate {
                new Thread(pet.ListenForShellFiles) { IsBackground = true, Name = "Shuangling Explorer requests" }.Start();
                if (login) pet.GreetLogin();
                if (path != null && !pet.AcceptShellFile(path))
                    ReportShellFailure("大肥龙无法接收这个文件。");
            };
            app.SessionEnding += delegate { pet.GreetShutdown(); };
            app.Run(pet);
        }
    }

    private static void ReportShellFailure(string message)
    {
        Environment.ExitCode = 1;
        MessageBox.Show(message, "大肥龙 · 文件回收", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string ShellCommand()
    {
        return "\"" + Assembly.GetExecutingAssembly().Location + "\" " + ShellRecycleArgument + " \"%1\"";
    }

    private static bool ShellVerbEnabled()
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(ShellVerb + @"\command"))
                return key != null && String.Equals(key.GetValue(null) as string, ShellCommand(), StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Security.SecurityException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    private static bool SetShellVerb(bool enabled)
    {
        try
        {
            if (enabled)
            {
                using (var key = Registry.CurrentUser.CreateSubKey(ShellVerb))
                {
                    key.SetValue(null, "让大肥龙删除");
                    key.SetValue("Icon", "\"" + Assembly.GetExecutingAssembly().Location + "\",0");
                    key.SetValue("MultiSelectModel", "Single");
                    using (var command = key.CreateSubKey("command"))
                        command.SetValue(null, ShellCommand(), RegistryValueKind.String);
                }
            }
            else if (ShellVerbEnabled())
                Registry.CurrentUser.DeleteSubKeyTree(ShellVerb, false);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            return ShellVerbEnabled() == enabled;
        }
        catch (System.Security.SecurityException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    private void AddShellRecycleMenu(ContextMenu menu)
    {
        var option = new MenuItem { Header = "文件右键菜单 · 让大肥龙删除", IsCheckable = true };
        menu.Opened += delegate { option.IsChecked = ShellVerbEnabled(); };
        option.Click += delegate {
            if (!SetShellVerb(option.IsChecked)) ShowEffect("文件右键菜单设置失败");
            option.IsChecked = ShellVerbEnabled();
        };
        menu.Items.Add(option);
    }

    private static bool ShellPathAllowed(string path)
    {
        return !String.IsNullOrEmpty(path) && path.Length <= ShellMaxPathBytes / 2 &&
            path.Length >= 3 && path[1] == ':' && path[2] == '\\' && path.IndexOf('\0') < 0 && File.Exists(path);
    }

    private bool AcceptShellFile(string path)
    {
        if (!ShellPathAllowed(path) || !ShellVerbEnabled()) return false;
        using (var identity = WindowsIdentity.GetCurrent())
        {
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;
        }
        return QueueShellRecycle(path);
    }

    private static string ShellPipeName()
    {
        using (var identity = WindowsIdentity.GetCurrent())
        using (var process = Process.GetCurrentProcess())
            return "Shuangling.Recycle." + identity.User.Value + "." + process.SessionId;
    }

    private static PipeSecurity ShellPipeSecurity()
    {
        using (var identity = WindowsIdentity.GetCurrent())
        {
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
            security.AddAccessRule(new PipeAccessRule(network, PipeAccessRights.FullControl, AccessControlType.Deny));
            SecurityIdentifier logon = identity.User;
            foreach (SecurityIdentifier group in identity.Groups)
            {
                if (group.IsWellKnown(WellKnownSidType.LogonIdsSid)) { logon = group; break; }
            }
            security.AddAccessRule(new PipeAccessRule(logon, PipeAccessRights.FullControl, AccessControlType.Allow));
            return security;
        }
    }

    private static bool SendShellFile(string path)
    {
        try
        {
            using (var pipe = new NamedPipeClientStream(".", ShellPipeName(), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
            {
                pipe.Connect(5000);
                byte[] data = ShellPathEncoding.GetBytes(path);
                byte[] length = BitConverter.GetBytes(data.Length);
                pipe.Write(length, 0, length.Length);
                pipe.Write(data, 0, data.Length);
                byte[] accepted = new byte[1];
                return ReadShellBytes(pipe, accepted) && accepted[0] == 1;
            }
        }
        catch (TimeoutException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (EncoderFallbackException) { return false; }
    }

    private void ListenForShellFiles()
    {
        string pipeName = ShellPipeName();
        PipeSecurity security = ShellPipeSecurity();
        while (!Dispatcher.HasShutdownStarted)
        {
            try
            {
                using (var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security))
                {
                    pipe.WaitForConnection();
                    byte[] header = new byte[4];
                    if (!ReadShellBytes(pipe, header)) continue;
                    int length = BitConverter.ToInt32(header, 0);
                    if (length < 2 || length > ShellMaxPathBytes || (length & 1) != 0) continue;
                    byte[] bytes = new byte[length];
                    if (!ReadShellBytes(pipe, bytes)) continue;
                    string file = ShellPathEncoding.GetString(bytes);
                    bool accepted = (bool)Dispatcher.Invoke(DispatcherPriority.Normal, new Func<bool>(delegate { return AcceptShellFile(file); }));
                    pipe.WriteByte(accepted ? (byte)1 : (byte)0);
                }
            }
            catch (IOException) { Thread.Sleep(60); }
            catch (UnauthorizedAccessException) { return; }
            catch (DecoderFallbackException) { }
            catch (OperationCanceledException) { return; }
        }
    }

    private static bool ReadShellBytes(PipeStream pipe, byte[] buffer)
    {
        int read = 0;
        var timer = Stopwatch.StartNew();
        while (read < buffer.Length)
        {
            IAsyncResult pending = pipe.BeginRead(buffer, read, buffer.Length - read, null, null);
            int count;
            using (var completed = pending.AsyncWaitHandle)
            {
                if (!completed.WaitOne(Math.Max(0, 10000 - (int)timer.ElapsedMilliseconds))) return false;
                count = pipe.EndRead(pending);
            }
            if (count == 0) return false;
            read += count;
        }
        return true;
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}