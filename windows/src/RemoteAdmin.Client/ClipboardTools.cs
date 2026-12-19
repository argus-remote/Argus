using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

/// <summary>Clipboard access. The Windows clipboard requires an STA thread.</summary>
internal static class ClipboardTools
{
    public static string GetText() => RunSta(() => Clipboard.ContainsText() ? Clipboard.GetText() : "");

    /// <summary>Text and/or PNG image (base64) currently on the clipboard.</summary>
    public static (string Text, string Image) Get() => RunSta(() =>
    {
        var text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
        var image = "";
        if (Clipboard.ContainsImage())
        {
            using var bitmap = Clipboard.GetImage();
            if (bitmap is not null)
            {
                using var memory = new MemoryStream();
                bitmap.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
                image = Convert.ToBase64String(memory.ToArray());
            }
        }

        return (text, image);
    });

    public static void Set(string? text, string? image) => RunSta(() =>
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!string.IsNullOrEmpty(image))
                {
                    using var memory = new MemoryStream(Convert.FromBase64String(image));
                    using var bitmap = new Bitmap(memory);
                    Clipboard.SetImage(bitmap);
                }
                else
                {
                    Clipboard.SetText(text ?? "");
                }

                return true;
            }
            catch (ExternalException) when (attempt < 4)
            {
                Thread.Sleep(100);
            }
        }
    });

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
