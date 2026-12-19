using System.Runtime.InteropServices;
using NAudio.MediaFoundation;

namespace RemoteAdmin.Shared.MediaFoundation;

/// <summary>
/// The subset of ICodecAPI needed to tune the H.264 encoder. Values are passed as
/// VARIANTs (the CLR marshals <see cref="object"/> as VT_VARIANT when asked to).
/// </summary>
[ComImport]
[Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICodecAPI
{
    [PreserveSig] int IsSupported(in Guid api);
    [PreserveSig] int IsModifiable(in Guid api);
    [PreserveSig] int GetParameterRange(in Guid api, IntPtr minimum, IntPtr maximum, IntPtr steppingDelta);
    [PreserveSig] int GetParameterValues(in Guid api, IntPtr values, out int valuesCount);
    [PreserveSig] int GetDefaultValue(in Guid api, IntPtr value);
    [PreserveSig] int GetValue(in Guid api, IntPtr value);
    [PreserveSig] int SetValue(in Guid api, [MarshalAs(UnmanagedType.Struct)] ref object value);
    [PreserveSig] int RegisterForEvent(in Guid api, IntPtr userData);
    [PreserveSig] int UnregisterForEvent(in Guid api);
    [PreserveSig] int SetAllDefaults();
    [PreserveSig] int SetValueWithNotify(in Guid api, [MarshalAs(UnmanagedType.Struct)] ref object value, IntPtr changedParam, out int changedParamCount);
    [PreserveSig] int SetAllDefaultsWithNotify(IntPtr changedParam, out int changedParamCount);
    [PreserveSig] int GetAllSettings(IntPtr stream);
    [PreserveSig] int SetAllSettings(IntPtr stream);
    [PreserveSig] int SetAllSettingsWithNotify(IntPtr stream, IntPtr changedParam, out int changedParamCount);
}

/// <summary>Best-effort access to an MFT's ICodecAPI: unsupported settings are silently ignored.</summary>
internal sealed class CodecApi
{
    private readonly ICodecAPI? _api;

    public CodecApi(object transform)
    {
        try
        {
            _api = transform as ICodecAPI;
        }
        catch
        {
            _api = null;
        }
    }

    public bool TrySet(Guid api, object value)
    {
        if (_api is null)
        {
            return false;
        }

        try
        {
            return _api.SetValue(api, ref value) == 0;
        }
        catch
        {
            return false;
        }
    }
}
