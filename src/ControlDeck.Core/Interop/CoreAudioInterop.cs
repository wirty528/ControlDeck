using System.Runtime.InteropServices;

namespace ControlDeck.Core.Interop;

internal static class CoreAudioConstants
{
    public const int DataFlowRender = 0;
    public const int DataFlowCapture = 1;
    public const uint DeviceStateActive = 0x00000001;
    public const uint ClsCtxAll = 0x17;
    public const uint StgmRead = 0x00000000;

    public const int RoleConsole = 0;
    public const int RoleMultimedia = 1;
    public const int RoleCommunications = 2;

    public const ushort VtLpwstr = 31;

    public static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    public static readonly Guid ClsidPolicyConfigClient = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    public static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    public static readonly Guid IidDeviceTopology = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
    public static readonly Guid IidAudioVolumeLevel = new("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC");

    public static readonly PropertyKey DeviceFriendlyNameKey = new(
        new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    [DllImport("ole32.dll")]
    public static extern int PropVariantClear(ref PropVariant pvar);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid FormatId;
    public uint PropertyId;

    public PropertyKey(Guid formatId, uint propertyId)
    {
        FormatId = formatId;
        PropertyId = propertyId;
    }
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    [FieldOffset(0)]
    public ushort VarType;

    [FieldOffset(8)]
    public nint PointerValue;

    public readonly string? GetStringValue()
    {
        if (VarType == CoreAudioConstants.VtLpwstr && PointerValue != 0)
        {
            return Marshal.PtrToStringUni(PointerValue);
        }

        return null;
    }
}

[ComImport]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig]
    int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection? devices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);

    [PreserveSig]
    int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice? device);

    [PreserveSig]
    int RegisterEndpointNotificationCallback(nint client);

    [PreserveSig]
    int UnregisterEndpointNotificationCallback(nint client);
}

[ComImport]
[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig]
    int GetCount(out uint count);

    [PreserveSig]
    int Item(uint index, out IMMDevice? device);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig]
    int Activate(
        ref Guid iid,
        uint clsCtx,
        nint activationParams,
        [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);

    [PreserveSig]
    int OpenPropertyStore(uint stgmAccess, out IPropertyStore? properties);

    [PreserveSig]
    int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);

    [PreserveSig]
    int GetState(out uint state);
}

[ComImport]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig]
    int GetCount(out uint count);

    [PreserveSig]
    int GetAt(uint index, out PropertyKey key);

    [PreserveSig]
    int GetValue(ref PropertyKey key, out PropVariant value);

    [PreserveSig]
    int SetValue(ref PropertyKey key, ref PropVariant value);

    [PreserveSig]
    int Commit();
}

[ComImport]
[Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    [PreserveSig]
    int RegisterControlChangeNotify(nint notify);

    [PreserveSig]
    int UnregisterControlChangeNotify(nint notify);

    [PreserveSig]
    int GetChannelCount(out uint channelCount);

    [PreserveSig]
    int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);

    [PreserveSig]
    int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);

    [PreserveSig]
    int GetMasterVolumeLevel(out float levelDb);

    [PreserveSig]
    int GetMasterVolumeLevelScalar(out float level);

    [PreserveSig]
    int SetChannelVolumeLevel(uint channelNumber, float levelDb, ref Guid eventContext);

    [PreserveSig]
    int SetChannelVolumeLevelScalar(uint channelNumber, float level, ref Guid eventContext);

    [PreserveSig]
    int GetChannelVolumeLevel(uint channelNumber, out float levelDb);

    [PreserveSig]
    int GetChannelVolumeLevelScalar(uint channelNumber, out float level);

    [PreserveSig]
    int SetMute([MarshalAs(UnmanagedType.Bool)] bool isMuted, ref Guid eventContext);

    [PreserveSig]
    int GetMute([MarshalAs(UnmanagedType.Bool)] out bool isMuted);
}

[ComImport]
[Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioPolicyConfig
{
    [PreserveSig] int UnusedSlot0(nint a, nint b);
    [PreserveSig] int UnusedSlot1(nint a, int b, nint c);
    [PreserveSig] int UnusedSlot2(nint a);
    [PreserveSig] int UnusedSlot3(nint a, nint b, nint c);
    [PreserveSig] int UnusedSlot4(nint a, int b, nint c, nint d);
    [PreserveSig] int UnusedSlot5(nint a, nint b);
    [PreserveSig] int UnusedSlot6(nint a, nint b);
    [PreserveSig] int UnusedSlot7(nint a, nint b);
    [PreserveSig] int UnusedSlot8(nint a, int b, nint c, nint d);
    [PreserveSig] int UnusedSlot9(nint a, int b, nint c, nint d);

    [PreserveSig]
    int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);

    [PreserveSig]
    int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool isVisible);
}

[ComImport]
[Guid("2A07407E-6497-4A18-9787-32F79BD0D98F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDeviceTopology
{
    [PreserveSig] int GetConnectorCount(out uint count);
    [PreserveSig] int GetConnector(uint index, out IConnector? connector);
    [PreserveSig] int GetSubunitCount(out uint count);
    [PreserveSig] int GetSubunit(uint index, out nint subunit);
    [PreserveSig] int GetPartById(uint id, out IPart? part);
    [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string? deviceId);
    [PreserveSig] int GetSignalPath(IPart partFrom, IPart partTo, [MarshalAs(UnmanagedType.Bool)] bool rejectMixedPaths, out IPartsList? parts);
}

[ComImport]
[Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IConnector
{
    [PreserveSig] int GetType(out int type);
    [PreserveSig] int GetDataFlow(out int flow);
    [PreserveSig] int ConnectTo(IConnector connectTo);
    [PreserveSig] int Disconnect();
    [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
    [PreserveSig] int GetConnectedTo(out IConnector? connectedTo);
    [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string? connectorId);
    [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string? deviceId);
}

[ComImport]
[Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPart
{
    [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
    [PreserveSig] int GetLocalId(out uint id);
    [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string? globalId);
    [PreserveSig] int GetPartType(out int partType);
    [PreserveSig] int GetSubType(out Guid subType);
    [PreserveSig] int GetControlInterfaceCount(out uint count);
    [PreserveSig] int GetControlInterface(uint index, out nint interfaceDesc);
    [PreserveSig] int EnumPartsIncoming(out IPartsList? parts);
    [PreserveSig] int EnumPartsOutgoing(out IPartsList? parts);
    [PreserveSig] int GetTopologyObject(out IDeviceTopology? topology);
    [PreserveSig] int Activate(uint clsCtx, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
    [PreserveSig] int RegisterControlChangeCallback(ref Guid riid, nint notify);
    [PreserveSig] int UnregisterControlChangeCallback(nint notify);
}

[ComImport]
[Guid("6DAA848C-5EB0-45CC-AEA5-998A2CDA1FFB")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPartsList
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetPart(uint index, out IPart? part);
}

[ComImport]
[Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioVolumeLevel
{
    [PreserveSig] int GetChannelCount(out uint channelCount);
    [PreserveSig] int GetLevelRange(uint channel, out float minLevelDb, out float maxLevelDb, out float stepping);
    [PreserveSig] int GetLevel(uint channel, out float levelDb);
    [PreserveSig] int SetLevel(uint channel, float levelDb, ref Guid eventContext);
    [PreserveSig] int SetLevelUniform(float levelDb, ref Guid eventContext);
    [PreserveSig] int SetLevelAllChannels([MarshalAs(UnmanagedType.LPArray)] float[] levelsDb, uint channelCount, ref Guid eventContext);
}
