using System.Runtime.ExceptionServices;
using System.Windows.Threading;

namespace DeskFerry.App.Tests;

internal static class UiThread
{
    /// <summary>Windows need a thread of their own kind with a message loop.</summary>
    public static void Run(Func<Task> test)
    {
        Exception? problem = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test();
                }
                catch (Exception e)
                {
                    problem = e;
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (problem is not null)
            ExceptionDispatchInfo.Throw(problem);
    }
}
