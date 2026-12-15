namespace RemoteAdmin.Shared.MediaFoundation;

/// <summary>
/// Media Foundation GUIDs and constants that NAudio does not expose. Values are the
/// ones defined by the Windows SDK headers (mfapi.h, mfidl.h and codecapi.h).
/// </summary>
public static class MfGuids
{
    private static Guid FourCc(uint fourCc) =>
        new((int)fourCc, 0, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);

    // ---------------------------------------------------------------- media subtypes

    public static readonly Guid VideoFormatH264 = FourCc(0x34363248); // 'H264'
    public static readonly Guid VideoFormatNv12 = FourCc(0x3231564E); // 'NV12'

    // ---------------------------------------------------------------- media type attributes

    public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MaxKeyframeSpacing = new("c16eb52b-73a1-476f-8d62-839d6a020652");

    /// <summary>Progressive frames (MFVideoInterlace_Progressive).</summary>
    public const int InterlaceProgressive = 2;

    // ---------------------------------------------------------------- transform attributes

    public static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");

    // ---------------------------------------------------------------- codec API

    public static readonly Guid CodecLowLatency = new("9d3ecd55-89e8-490a-970a-0c9548d5a56e");
    public static readonly Guid CodecRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid CodecMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid CodecMaxBitRate = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465");
    public static readonly Guid CodecBufferSize = new("0db96574-b6a4-4c8b-8106-3773de0310cd");
    public static readonly Guid CodecGopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid CodecBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid CodecForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

    /// <summary>eAVEncCommonRateControlMode_CBR.</summary>
    public const uint RateControlCbr = 0;

    // ---------------------------------------------------------------- HRESULTs

    public const int ENotAccepting = unchecked((int)0xC00D36B5);
    public const int ETransformNeedMoreInput = unchecked((int)0xC00D6D72);
    public const int ETransformStreamChange = unchecked((int)0xC00D6D61);
    public const int ETransformTypeNotSet = unchecked((int)0xC00D6D60);
}
