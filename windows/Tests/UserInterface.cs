using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace EddaMarkdown.Tests;

/// <summary>The one thread that windows live on. WPF allows a single app per process.</summary>
internal static class UserInterface
{
    private static readonly Lazy<Dispatcher> Thread = new(Start);

    public static void Run(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        Thread.Value.Invoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        failure?.Throw();
    }

    /// <summary>Lets everything happen that waits for its turn, such as layout.</summary>
    public static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    /// <summary>Waits until something that takes time has happened.</summary>
    public static void WaitFor(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.IsTrue(DateTime.UtcNow < end, "It did not happen in time.");
            Settle();
            System.Threading.Thread.Sleep(10);
        }
    }

    private static Dispatcher Start()
    {
        var started = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            // Not the real app, because that would start with the settings of the user.
            _ = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
                Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/EddaMarkdown;component/Ui/Styles.xaml") },
            };
            started.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task.Result;
    }
}
