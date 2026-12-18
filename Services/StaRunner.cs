namespace Z8Wall.Services;

/// <summary>Runs a delegate on a dedicated STA thread (required for Shell COM calls).</summary>
public static class StaRunner
{
    public static Task<T> RunAsync<T>(Func<T> action)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                tcs.TrySetResult(action());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Z8Wall STA worker"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    public static Task RunAsync(Action action) => RunAsync<bool>(() => { action(); return true; });
}
