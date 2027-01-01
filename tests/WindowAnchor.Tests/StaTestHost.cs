using System.Windows;
using System.Windows.Threading;

namespace WindowAnchor.Tests;

/// <summary>
/// Hosts a single persistent WPF Application and STA dispatcher for all UI tests in this assembly.
/// </summary>
internal static class StaTestHost
{
    private static readonly object Sync = new();
    private static Dispatcher? _dispatcher;

    internal static void Run(Action action)
    {
        Dispatcher dispatcher = EnsureDispatcher();
        Exception? failure = null;
        dispatcher.Invoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        Assert.Null(failure);
    }

    internal static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static Dispatcher EnsureDispatcher()
    {
        lock (Sync)
        {
            if (_dispatcher is not null)
                return _dispatcher;

            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary());
                    app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
                }

                _dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return _dispatcher!;
        }
    }
}
