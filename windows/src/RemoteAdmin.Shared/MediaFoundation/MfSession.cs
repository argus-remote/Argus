using NAudio.MediaFoundation;

namespace RemoteAdmin.Shared.MediaFoundation;

/// <summary>Owns the process-wide Media Foundation lifetime and the MFT plumbing shared by the encoder and decoder.</summary>
internal static class MfSession
{
    private static readonly object Sync = new();
    private static int _references;

    /// <summary>Reference-counted MFStartup/MFShutdown so the platform is initialized once per process.</summary>
    public static void Startup()
    {
        lock (Sync)
        {
            if (_references++ == 0)
            {
                MediaFoundationApi.Startup();
            }
        }
    }

    public static void Shutdown()
    {
        lock (Sync)
        {
            if (_references > 0 && --_references == 0)
            {
                MediaFoundationApi.Shutdown();
            }
        }
    }

    public static long Pack(int high, int low) => ((long)high << 32) | (uint)low;

    public static IMFMediaType CreateVideoType(Guid subtype, int width, int height, int fps)
    {
        var type = MediaFoundationApi.CreateMediaType();
        type.SetGUID(MediaFoundationAttributes.MF_MT_MAJOR_TYPE, MediaTypes.MFMediaType_Video);
        type.SetGUID(MediaFoundationAttributes.MF_MT_SUBTYPE, subtype);
        type.SetUINT64(MfGuids.FrameSize, Pack(width, height));
        type.SetUINT64(MfGuids.FrameRate, Pack(fps, 1));
        type.SetUINT64(MfGuids.PixelAspectRatio, Pack(1, 1));
        type.SetUINT32(MfGuids.InterlaceMode, MfGuids.InterlaceProgressive);
        return type;
    }

    /// <summary>
    /// Activates the first synchronous MFT of a category that <paramref name="configure"/> accepts.
    /// Async (usually hardware) MFTs are skipped so the transform can be driven with the
    /// plain ProcessInput/ProcessOutput API.
    /// </summary>
    public static bool TryCreateTransform(Guid category, Func<IMFTransform, bool> configure, out IMFTransform? transform)
    {
        foreach (var activate in MediaFoundationApi.EnumerateTransforms(category))
        {
            try
            {
                activate.ActivateObject(typeof(IMFTransform).GUID, out var instance);
                var candidate = (IMFTransform)instance;
                if (IsAsync(candidate))
                {
                    continue;
                }

                if (configure(candidate))
                {
                    transform = candidate;
                    return true;
                }
            }
            catch
            {
                // Not a usable MFT: try the next one.
            }
        }

        transform = null;
        return false;
    }

    public static bool IsAsync(IMFTransform transform)
    {
        try
        {
            transform.GetAttributes(out var attributes);
            attributes.GetUINT32(MediaFoundationAttributes.MF_TRANSFORM_ASYNC, out var value);
            return value != 0;
        }
        catch
        {
            return false;
        }
    }
}
