using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

/// <summary>Clipboard access. The Windows clipboard requires an STA thread.</summary>
internal static class ClipboardTools
{
    public static string GetText() => RunSta(() => Clipboard.ContainsText() ? Clipboard.GetText() : "");

    public static void SetText(string text) => RunSta(() =>
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (ExternalException) when (attempt < 4)
            {
                Thread.Sleep(100);
            }
        }
    });

    private static T RunSta<T>(Func<T> action)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception exception)
            {
                error = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(10));
        if (error is not null)
        {
            throw error;
        }

        return result;
    }
}
