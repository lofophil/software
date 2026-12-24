using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace SubtitleDisplay
{
    public partial class App : Application
    {
        Mutex? _single;

        protected override void OnStartup(StartupEventArgs e)
        {
            TimingTrace.Enabled = Array.IndexOf(e.Args, "--timing") >= 0;
            if (Array.IndexOf(e.Args, "--exit") >= 0)
            {
                try { using var ev = EventWaitHandle.OpenExisting(ExitName); ev.Set(); } catch { }
                Shutdown(); return;
            }
            if (e.Args.Length > 1 && e.Args[0] == "--set-autostart")
            {
                AutoStart.Set(e.Args[1] == "on");
                Shutdown();
                return;
            }

            bool startInTray = Array.IndexOf(e.Args, "--tray") >= 0;

            _single = new Mutex(true, "SubtitleDisplay.SingleInstance" + Clock.Scope, out bool created);
            if (!created)
            {
                // already running (maybe hidden in the tray): ask that copy to show its window
                if (!startInTray)
                {
                    try { using var ev = EventWaitHandle.OpenExisting(ShowEventName); ev.Set(); }
                    catch { }
                }
                Shutdown();
                return;
            }

            DispatcherUnhandledException += OnUnhandled;
            AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Event(LogCode.Fatal);

            base.OnStartup(e);
            var main = new MainWindow();
            SessionEnding += (_, _) => main.EndSession();
            MainWindow = main;
            main.Begin();
            if (!startInTray) main.Show();
            ListenForShowRequests(main);
        }

        static string ShowEventName => "SubtitleDisplay.ShowSettings" + Clock.Scope;
        EventWaitHandle? _showEvent;

        void ListenForShowRequests(MainWindow main)
        {
            _exit = new EventWaitHandle(false, EventResetMode.AutoReset, ExitName);
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var t = new Thread(() =>
            {
                while (true)
                {
                    try { if (WaitHandle.WaitAny(new WaitHandle[] { _exit, _showEvent }) == 0) { Dispatcher.BeginInvoke(new Action(main.ExitApp)); return; } } catch { return; }
                    Dispatcher.BeginInvoke(new Action(main.ShowFromTray));
                }
            })
            { IsBackground = true, Name = "ShowRequests" };
            t.Start();
        }

        static string ExitName => "SubtitleDisplay.Exit." + Clock.Hash(Environment.ProcessPath!) + Clock.Scope;
        EventWaitHandle? _exit;
        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Event(LogCode.Ui);
            e.Handled = true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _single?.ReleaseMutex(); } catch { }
            try { _showEvent?.Dispose(); _exit?.Dispose(); } catch { }
            base.OnExit(e);
        }
    }
}
