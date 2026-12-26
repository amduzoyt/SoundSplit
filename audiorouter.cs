// audiorouter.cs — панель маршрутизации звука приложений в Windows
//
// GUI-версия audioroute: живёт в трее рядом с громкостью, показывает
// приложения, играющие звук, и позволяет каждому назначить своё устройство
// вывода (колонки/наушники/ТВ), поменять два приложения местами и
// переключать сохранённые раскладки («задачи») горячими клавишами.
//
// Настройки общие с системными «Громкость приложений и настройки устройств».
//
// Сборка: build.bat (штатный csc.exe, без Visual Studio)
// Формат: C# 5 (.NET Framework 4.x)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioRouter
{
    // ================= Перечисления и interop =================

    public enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }

    [Flags]
    public enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    public enum AudioSessionState { Inactive = 0, Active = 1, Expired = 2 }

    [Flags]
    public enum DeviceState { Active = 1, Disabled = 2, NotPresent = 4, Unplugged = 8 }

    public enum STGM { READ = 0 }

    public enum HRESULT : uint
    {
        S_OK = 0,
        S_FALSE = 1,
        ERROR_NOT_FOUND = 0x80070490
    }

    // Диагностический вывод: в консольной сборке виден в терминале,
    // в winexe-сборке никуда не выводится.
    internal static class Log
    {
        public static void Write(string message)
        {
            try { Console.Error.WriteLine(message); } catch { }
        }

        public static void Write(string message, Exception ex)
        {
            try
            {
                Console.Error.WriteLine(message + " " + ex.GetType().Name + ": " + ex.Message);
                var st = ex.StackTrace;
                if (!string.IsNullOrEmpty(st))
                {
                    var lines = st.Split('\n');
                    int take = Math.Min(5, lines.Length);
                    for (int i = 0; i < take; i++) Console.Error.WriteLine("    at " + lines[i].Trim());
                }
            }
            catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPERTYKEY
    {
        public Guid fmtid;
        public UIntPtr pid;
    }

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct PropVariant
    {
        [FieldOffset(0)] public VarEnum varType;
        [FieldOffset(8)] public IntPtr pwszVal;
        [FieldOffset(8)] public IntPtr punkVal;
        [FieldOffset(12)] public int tail; // выравнивание до 16 байт
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount([Out] out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PropVariant value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    public static class PropertyKeys
    {
        public static readonly PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            pid = (UIntPtr)14
        };
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        void Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.Interface)] out object ppInterface);
        [return: MarshalAs(UnmanagedType.Interface)] IPropertyStore OpenPropertyStore(STGM stgmAccess);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetId();
        DeviceState GetState();
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceCollection
    {
        uint GetCount();
        [return: MarshalAs(UnmanagedType.Interface)] IMMDevice Item(uint index);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [return: MarshalAs(UnmanagedType.Interface)] IMMDeviceCollection EnumAudioEndpoints(EDataFlow dataFlow, DeviceState dwStateMask);
        [return: MarshalAs(UnmanagedType.Interface)] IMMDevice GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role);
        [return: MarshalAs(UnmanagedType.Interface)] IMMDevice GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId);
        void RegisterEndpointNotificationCallback([MarshalAs(UnmanagedType.Interface)] object pClient);
        void UnregisterEndpointNotificationCallback([MarshalAs(UnmanagedType.Interface)] object pClient);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    public class MMDeviceEnumeratorClass { }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionManager2
    {
        void GetAudioSessionControl(ref Guid AudioSessionGuid, uint StreamFlags,
            [MarshalAs(UnmanagedType.Interface)] out object SessionControl);
        void GetSimpleAudioVolume(ref Guid AudioSessionGuid, uint StreamFlags,
            [MarshalAs(UnmanagedType.Interface)] out object AudioVolume);
        [return: MarshalAs(UnmanagedType.Interface)] IAudioSessionEnumerator GetSessionEnumerator();
        void RegisterSessionNotification([MarshalAs(UnmanagedType.Interface)] object SessionNotification);
        void UnregisterSessionNotification([MarshalAs(UnmanagedType.Interface)] object SessionNotification);
        void RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionID,
            [MarshalAs(UnmanagedType.Interface)] object duckNotification);
        void UnregisterDuckNotification([MarshalAs(UnmanagedType.Interface)] object duckNotification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [return: MarshalAs(UnmanagedType.Interface)] object GetSession(int SessionCount);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionControl2
    {
        void GetState(out AudioSessionState pRetVal);
        void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        void GetGroupingParam(out Guid pRetVal);
        void SetGroupingParam(ref Guid Override, ref Guid EventContext);
        void RegisterAudioSessionNotification([MarshalAs(UnmanagedType.Interface)] object NewNotifications);
        void UnregisterAudioSessionNotification([MarshalAs(UnmanagedType.Interface)] object NewNotifications);
        void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint processId);
        [PreserveSig] HRESULT IsSystemSoundsSession();
        void SetDuckingPreference(int optOut);
    }

    // Громкость конкретной сессии (получается QueryInterface от сессии перечислителя)
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute(bool bMute, ref Guid EventContext);
        [PreserveSig] int GetMute(out bool pbMute);
    }

    // Windows 10 1809 ... 21H1
    [ComImport, Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    public interface IAudioPolicyConfigDownlevel
    {
        int __incomplete__add_CtxVolumeChange();
        int __incomplete__remove_CtxVolumeChanged();
        int __incomplete__add_RingerVibrateStateChanged();
        int __incomplete__remove_RingerVibrateStateChange();
        int __incomplete__SetVolumeGroupGainForId();
        int __incomplete__GetVolumeGroupGainForId();
        int __incomplete__GetActiveVolumeGroupForEndpointId();
        int __incomplete__GetVolumeGroupsForEndpoint();
        int __incomplete__GetCurrentVolumeContext();
        int __incomplete__SetVolumeGroupMuteForId();
        int __incomplete__GetVolumeGroupMuteForId();
        int __incomplete__SetRingerVibrateState();
        int __incomplete__GetRingerVibrateState();
        int __incomplete__SetPreferredChatApplication();
        int __incomplete__ResetPreferredChatApplication();
        int __incomplete__GetPreferredChatApplication();
        int __incomplete__GetCurrentChatApplications();
        int __incomplete__add_ChatContextChanged();
        int __incomplete__remove_ChatContextChanged();
        [PreserveSig] HRESULT SetPersistedDefaultAudioEndpoint(uint processId, EDataFlow flow, ERole role, IntPtr deviceId);
        [PreserveSig] HRESULT GetPersistedDefaultAudioEndpoint(uint processId, EDataFlow flow, ERole role,
            [MarshalAs(UnmanagedType.HString)] out string deviceId);
        [PreserveSig] HRESULT ClearAllPersistedApplicationDefaultEndpoints();
    }

    // Windows 11 21H2 и новее
    [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    public interface IAudioPolicyConfig21H2
    {
        int __incomplete__add_CtxVolumeChange();
        int __incomplete__remove_CtxVolumeChanged();
        int __incomplete__add_RingerVibrateStateChanged();
        int __incomplete__remove_RingerVibrateStateChange();
        int __incomplete__SetVolumeGroupGainForId();
        int __incomplete__GetVolumeGroupGainForId();
        int __incomplete__GetActiveVolumeGroupForEndpointId();
        int __incomplete__GetVolumeGroupsForEndpoint();
        int __incomplete__GetCurrentVolumeContext();
        int __incomplete__SetVolumeGroupMuteForId();
        int __incomplete__GetVolumeGroupMuteForId();
        int __incomplete__SetRingerVibrateState();
        int __incomplete__GetRingerVibrateState();
        int __incomplete__SetPreferredChatApplication();
        int __incomplete__ResetPreferredChatApplication();
        int __incomplete__GetPreferredChatApplication();
        int __incomplete__GetCurrentChatApplications();
        int __incomplete__add_ChatContextChanged();
        int __incomplete__remove_ChatContextChanged();
        [PreserveSig] HRESULT SetPersistedDefaultAudioEndpoint(uint processId, EDataFlow flow, ERole role, IntPtr deviceId);
        [PreserveSig] HRESULT GetPersistedDefaultAudioEndpoint(uint processId, EDataFlow flow, ERole role,
            [MarshalAs(UnmanagedType.HString)] out string deviceId);
        [PreserveSig] HRESULT ClearAllPersistedApplicationDefaultEndpoints();
    }

    internal static class Combase
    {
        [DllImport("combase.dll", PreserveSig = false)]
        public static extern void RoGetActivationFactory(
            [MarshalAs(UnmanagedType.HString)] string activatableClassId,
            [In] ref Guid iid,
            [Out, MarshalAs(UnmanagedType.IInspectable)] out object factory);

        [DllImport("combase.dll", PreserveSig = false)]
        public static extern void WindowsCreateString(
            [MarshalAs(UnmanagedType.LPWStr)] string src, uint length, out IntPtr hstring);

        [DllImport("combase.dll")]
        public static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("ole32.dll")]
        public static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
    }

    public class AudioPolicyConfig
    {
        private const string DEVINTERFACE_AUDIO_RENDER = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
        private const string MMDEVAPI_TOKEN = @"\\?\SWD#MMDEVAPI#";

        private object _factory;

        // Environment.OSVersion без манифеста возвращает фиктивную версию —
        // реальную сборку берём из реестра.
        private static int RealBuild()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k == null) return Environment.OSVersion.Version.Build;
                    object b = k.GetValue("CurrentBuildNumber");
                    int v;
                    return int.TryParse(b as string, out v) ? v : Environment.OSVersion.Version.Build;
                }
            }
            catch { return Environment.OSVersion.Version.Build; }
        }

        private bool _isWin11 = RealBuild() >= 22000;

        public bool IsAvailable
        {
            get
            {
                try { Ensure(); return _factory != null; }
                catch { return false; }
            }
        }

        private void Ensure()
        {
            if (_factory != null) return;
            Combase.CoInitializeEx(IntPtr.Zero, 0x2);
            Guid iid = _isWin11 ? typeof(IAudioPolicyConfig21H2).GUID : typeof(IAudioPolicyConfigDownlevel).GUID;
            object factory;
            Combase.RoGetActivationFactory("Windows.Media.Internal.AudioPolicyConfig", ref iid, out factory);
            _factory = factory;
        }

        private HRESULT CallSet(uint processId, ERole role, IntPtr hstring)
        {
            if (_isWin11)
                return ((IAudioPolicyConfig21H2)_factory).SetPersistedDefaultAudioEndpoint(processId, EDataFlow.eRender, role, hstring);
            return ((IAudioPolicyConfigDownlevel)_factory).SetPersistedDefaultAudioEndpoint(processId, EDataFlow.eRender, role, hstring);
        }

        private string CallGet(uint processId, ERole role)
        {
            if (_isWin11)
            {
                string deviceId;
                HRESULT hr = ((IAudioPolicyConfig21H2)_factory).GetPersistedDefaultAudioEndpoint(processId, EDataFlow.eRender, role, out deviceId);
                return hr == HRESULT.S_OK ? UnpackDeviceId(deviceId) : null;
            }
            string deviceId2;
            HRESULT hr2 = ((IAudioPolicyConfigDownlevel)_factory).GetPersistedDefaultAudioEndpoint(processId, EDataFlow.eRender, role, out deviceId2);
            return hr2 == HRESULT.S_OK ? UnpackDeviceId(deviceId2) : null;
        }

        public HRESULT SetDefaultEndPoint(string deviceId, int processId)
        {
            Ensure();
            IntPtr hstring = IntPtr.Zero;
            try
            {
                if (!string.IsNullOrEmpty(deviceId))
                {
                    string str = MMDEVAPI_TOKEN + deviceId + DEVINTERFACE_AUDIO_RENDER;
                    Combase.WindowsCreateString(str, (uint)str.Length, out hstring);
                }
                HRESULT hr = CallSet((uint)processId, ERole.eMultimedia, hstring);
                if (hr == HRESULT.S_OK) hr = CallSet((uint)processId, ERole.eConsole, hstring);
                return hr;
            }
            finally
            {
                if (hstring != IntPtr.Zero) Combase.WindowsDeleteString(hstring);
            }
        }

        public string GetDefaultEndPoint(int processId)
        {
            try
            {
                Ensure();
                return CallGet((uint)processId, ERole.eMultimedia | ERole.eConsole);
            }
            catch { return null; }
        }

        private static string UnpackDeviceId(string deviceId)
        {
            if (deviceId == null) return null;
            if (deviceId.StartsWith(MMDEVAPI_TOKEN)) deviceId = deviceId.Substring(MMDEVAPI_TOKEN.Length);
            if (deviceId.EndsWith(DEVINTERFACE_AUDIO_RENDER)) deviceId = deviceId.Substring(0, deviceId.Length - DEVINTERFACE_AUDIO_RENDER.Length);
            return deviceId;
        }
    }

    // ================= Модель =================

    public class DeviceInfo
    {
        public string Id;
        public string Name;
    }

    public class AppInfo
    {
        public int Pid;
        public string ProcessName;
        public string DeviceId;
        public bool IsActive;
        public ISimpleAudioVolume VolumeControl;
        public float Volume;
        public string ExePath;
        public Image Icon;
    }

    // Иконки приложений: извлекаются из exe-файла запущенного процесса
    // и кэшируются по пути — извлечение каждый тик таймера недопустимо.
    public static class AppIcons
    {
        private static readonly Dictionary<string, Image> _cache =
            new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        // Иконка приложения: единая для exe, окна и трея — берётся из встроенного ресурса app.ico.
    private static Icon _appIcon;
    private static Icon _appIconLight;

    private static Icon LoadIconFromResource(string resourceName)
    {
        try
        {
            System.IO.Stream s = typeof(AppIcons).Assembly.GetManifestResourceStream(resourceName);
            if (s != null)
            {
                Icon icon = new Icon(s);
                s.Close();
                return icon;
            }
        }
        catch { }
        return null;
    }

    public static Icon AppIcon()
    {
        if (_appIcon != null) return _appIcon;
        _appIcon = LoadIconFromResource("app.ico");
        return _appIcon; // null — вызывающий рисует запасную
    }

    // Светлая версия иконки (для светлой темы); если ресурса нет — общая иконка.
    public static Icon LightIcon()
    {
        if (_appIconLight != null) return _appIconLight;
        _appIconLight = LoadIconFromResource("app_light.ico");
        if (_appIconLight == null) _appIconLight = AppIcon();
        return _appIconLight;
    }

    // Иконка под текущую тему: тёмная для тёмной, светлая для светлой.
    public static Icon ThemeIcon(bool dark)
    {
        return dark ? AppIcon() : LightIcon();
    }

    private static Icon _badgeDark;
    private static Icon _badgeLight;

    // Значок в едином стиле логотипа: скруглённый квадрат с волной, расцветка под тему.
    public static Icon BadgeThemeIcon(bool dark)
    {
        if (dark && _badgeDark != null) return _badgeDark;
        if (!dark && _badgeLight != null) return _badgeLight;

        Bitmap bmp = new Bitmap(64, 64);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Color back1 = dark ? Color.FromArgb(38, 40, 45) : Color.FromArgb(250, 250, 252);
            Color back2 = dark ? Color.FromArgb(24, 25, 28) : Color.FromArgb(214, 219, 226);
            Color wave = dark ? Color.FromArgb(94, 234, 212) : Color.FromArgb(0, 120, 212);
            Color wave2 = dark ? Color.FromArgb(88, 166, 255) : Color.FromArgb(13, 148, 136);
            using (System.Drawing.Drawing2D.GraphicsPath tile = RoundedTile())
            using (System.Drawing.Drawing2D.LinearGradientBrush back =
                new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 64, 64), back1, back2, 100f))
            using (System.Drawing.Drawing2D.LinearGradientBrush br =
                new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 64, 64), wave, wave2, 90f))
            using (Pen glow = new Pen(Color.FromArgb(90, wave), 7f))
            using (Pen p = new Pen(br, 3.6f))
            {
                g.FillPath(back, tile);
                g.DrawPath(glow, WavePath());
                g.DrawPath(p, WavePath());
                using (SolidBrush dot = new SolidBrush(dark ? Color.FromArgb(235, 248, 252) : Color.White))
                {
                    g.FillEllipse(dot, 28, 28, 8, 8);
                }
            }
        }
        Icon result = Icon.FromHandle(bmp.GetHicon());
        bmp.Dispose();
        if (dark) _badgeDark = result; else _badgeLight = result;
        return result;
    }

    // Скруглённый квадрат-плашка логотипа.
    private static System.Drawing.Drawing2D.GraphicsPath RoundedTile()
    {
        System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath();
        p.AddArc(4, 4, 20, 20, 180, 90);
        p.AddArc(40, 4, 20, 20, 270, 90);
        p.AddArc(40, 40, 20, 20, 0, 90);
        p.AddArc(4, 40, 20, 20, 90, 90);
        p.CloseFigure();
        return p;
    }

    // Одна волна разделяется на две: из центра расходятся два потока,
    // закрученные в противоположные стороны — композиция центрально-симметрична.
    private static System.Drawing.Drawing2D.GraphicsPath WavePath()
    {
        System.Drawing.Drawing2D.GraphicsPath path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddCurve(new Point[] { new Point(4, 36), new Point(16, 24), new Point(31, 32) }, 0.5f);
        path.StartFigure();
        path.AddCurve(new Point[] { new Point(31, 32), new Point(48, 40), new Point(60, 28) }, 0.5f);
        return path;
    }

    public static Image Get(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return null;
            Image cached;
            if (_cache.TryGetValue(exePath, out cached)) return cached;
            Image icon = null;
            try
            {
                using (Icon native = Icon.ExtractAssociatedIcon(exePath))
                {
                    if (native != null) icon = native.ToBitmap();
                }
            }
            catch { icon = null; }
            _cache[exePath] = icon;
            return icon;
        }
    }

    public static class AudioCore
    {
        public static readonly AudioPolicyConfig Policy = new AudioPolicyConfig();

        private static IMMDeviceEnumerator _enumerator;
        private static IMMDeviceEnumerator Enumer
        {
            get
            {
                if (_enumerator == null) _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
                return _enumerator;
            }
        }

        public static string DefaultDeviceId()
        {
            try
            {
                IMMDevice dev = Enumer.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia);
                return dev == null ? null : dev.GetId();
            }
            catch { return null; }
        }

        public static List<DeviceInfo> GetDevices()
        {
            var result = new List<DeviceInfo>();
            try
            {
                IMMDeviceCollection col = Enumer.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active);
                uint n = col.GetCount();
                for (uint i = 0; i < n; i++)
                {
                    try
                    {
                        IMMDevice dev = col.Item(i);
                        result.Add(new DeviceInfo { Id = dev.GetId(), Name = GetDeviceName(dev) });
                    }
                    catch (Exception ex) { Log.Write("[device] item " + i + " error", ex); }
                }
            }
            catch (Exception ex)
            {
                Log.Write("[audio] EnumAudioEndpoints error", ex);
            }
            return result;
        }

        private static string GetDeviceName(IMMDevice dev)
        {
            try
            {
                IPropertyStore store = dev.OpenPropertyStore(STGM.READ);
                PropVariant pv;
                PROPERTYKEY key = PropertyKeys.PKEY_Device_FriendlyName;
                if (store.GetValue(ref key, out pv) == 0 &&
                    pv.varType == VarEnum.VT_LPWSTR && pv.pwszVal != IntPtr.Zero)
                {
                    return Marshal.PtrToStringUni(pv.pwszVal);
                }
            }
            catch { }
            return "(без имени)";
        }

        public static List<AppInfo> GetApps()
        {
            var seen = new Dictionary<int, AppInfo>();
            List<DeviceInfo> devices = GetDevices();

            foreach (DeviceInfo dev in devices)
            {
                try
                {
                    IMMDevice device = Enumer.GetDevice(dev.Id);
                    object mgrObj;
                    Guid iid = typeof(IAudioSessionManager2).GUID;
                    device.Activate(ref iid, 0x1, IntPtr.Zero, out mgrObj);
                    IAudioSessionManager2 mgr = (IAudioSessionManager2)mgrObj;

                    IAudioSessionEnumerator sessions = mgr.GetSessionEnumerator();
                    int count;
                    int hrCount = sessions.GetCount(out count);
                    if (hrCount != 0)
                    {
                        Log.Write("[sessions] " + dev.Name + " GetCount hr=0x" + ((uint)hrCount).ToString("X8"));
                        continue;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        try
                        {
                            IAudioSessionControl2 ctl = (IAudioSessionControl2)sessions.GetSession(i);

                            AudioSessionState state;
                            ctl.GetState(out state);
                            if (state == AudioSessionState.Expired) continue;
                            if (ctl.IsSystemSoundsSession() == HRESULT.S_OK) continue;

                            uint pidRaw;
                            if (ctl.GetProcessId(out pidRaw) != 0 || pidRaw == 0) continue;
                            int pid = (int)pidRaw;
                            if (pid == Process.GetCurrentProcess().Id) continue;
                            if (seen.ContainsKey(pid)) continue;

                            string procName;
                            string exePath = null;
                            try
                            {
                                Process p = Process.GetProcessById(pid);
                                procName = p.ProcessName;
                                try { exePath = p.MainModule.FileName; } catch { }
                            }
                            catch { procName = "pid_" + pid; }

                            ISimpleAudioVolume vol = null;
                            try { vol = (ISimpleAudioVolume)ctl; }
                            catch (InvalidCastException) { }
                            float level = 1f;
                            if (vol != null)
                            {
                                try { vol.GetMasterVolume(out level); }
                                catch (COMException) { }
                            }

                            seen[pid] = new AppInfo
                            {
                                Pid = pid,
                                ProcessName = procName,
                                DeviceId = dev.Id,
                                IsActive = state == AudioSessionState.Active,
                                VolumeControl = vol,
                                Volume = level,
                                ExePath = exePath,
                                Icon = AppIcons.Get(exePath)
                            };
                        }
                        catch (Exception ex)
                        {
                            Log.Write("[session] item " + i + " error", ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("[device] " + dev.Name + " error", ex);
                }
            }

            foreach (AppInfo app in seen.Values)
            {
                string assigned = Policy.GetDefaultEndPoint(app.Pid);
                if (!string.IsNullOrEmpty(assigned)) app.DeviceId = assigned;
            }

            var list = new List<AppInfo>(seen.Values);
            list.Sort(delegate(AppInfo a, AppInfo b)
            {
                return string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static bool SetAppDevice(AppInfo app, DeviceInfo device)
        {
            return Policy.SetDefaultEndPoint(device == null ? null : device.Id, app.Pid) == HRESULT.S_OK;
        }
    }

    // ================= Профили («задачи») =================

    public class ProfileItem
    {
        public string ProcessName;
        public string DeviceId;
    }

    public class Profile
    {
        public string Name;
        public List<ProfileItem> Items = new List<ProfileItem>();
    }

    public static class ProfileStore
    {
        private static string FilePath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioRouter");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return Path.Combine(dir, "profiles.tsv");
            }
        }

        public static List<Profile> Load()
        {
            var result = new List<Profile>();
            try
            {
                if (!File.Exists(FilePath)) return result;
                string[] lines = File.ReadAllLines(FilePath);
                Profile current = null;
                foreach (string raw in lines)
                {
                    if (raw.Length == 0) continue;
                    if (raw.StartsWith("#"))
                    {
                        current = new Profile { Name = raw.Substring(1) };
                        result.Add(current);
                        continue;
                    }
                    string[] parts = raw.Split('\t');
                    if (parts.Length >= 2 && current != null)
                    {
                        current.Items.Add(new ProfileItem { ProcessName = parts[0], DeviceId = parts[1] });
                    }
                }
            }
            catch { }
            return result;
        }

        public static void Save(List<Profile> profiles)
        {
            try
            {
                using (var w = new StreamWriter(FilePath, false))
                {
                    foreach (Profile p in profiles)
                    {
                        w.WriteLine("#" + p.Name);
                        foreach (ProfileItem item in p.Items)
                        {
                            w.WriteLine(item.ProcessName + "\t" + item.DeviceId);
                        }
                    }
                }
            }
            catch { }
        }
    }

    // ================= Тема и настройки =================

    public static class SettingsStore
    {
        private static bool _loaded;
        private static bool _dark;

        private static string Dir
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AudioRouter");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string FilePath { get { return Path.Combine(Dir, "settings.txt"); } }

        public static bool IsDark
        {
            get
            {
                if (!_loaded)
                {
                    _loaded = true;
                    bool? saved = LoadSaved();
                    _dark = saved.HasValue ? saved.Value : SystemPrefersDark();
                }
                return _dark;
            }
            set
            {
                _dark = value;
                _loaded = true;
                try { SaveFile(); } catch { }
            }
        }

        private static string _language;

        // Язык интерфейса: "ru" или "en", сохраняется вместе с темой.
        public static string Language
        {
            get
            {
                if (_language == null)
                {
                    _language = "ru";
                    try
                    {
                        if (File.Exists(FilePath))
                        {
                            foreach (string line in File.ReadAllLines(FilePath))
                            {
                                if (line.StartsWith("language=", StringComparison.OrdinalIgnoreCase))
                                    _language = line.Substring(9).Trim() == "en" ? "en" : "ru";
                            }
                        }
                    }
                    catch { }
                }
                return _language;
            }
            set
            {
                _language = value;
                try { SaveFile(); } catch { }
            }
        }

        private static void SaveFile()
        {
            File.WriteAllText(FilePath,
                "theme=" + (_dark ? "dark" : "light") + Environment.NewLine +
                "language=" + Language + Environment.NewLine);
        }

        private static bool? LoadSaved()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    if (line.StartsWith("theme=", StringComparison.OrdinalIgnoreCase))
                    {
                        return line.Substring(6).Trim().Equals("dark", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch { }
            return null;
        }

        // При первом запуске ориентируемся на тему, выбранную в Параметрах Windows:
        // 1 = светлая тема приложений, 0 = тёмная.
        private static bool SystemPrefersDark()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k == null) return false;
                    object v = k.GetValue("AppsUseLightTheme");
                    return v is int ? ((int)v == 0) : false;
                }
            }
            catch { return false; }
        }
    }

    // Цвета в духе системных настроек Windows (светлая/тёмная тема).
    public static class AppTheme
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static bool IsDark { get { return SettingsStore.IsDark; } }

        public static Color WindowBack { get { return IsDark ? Color.FromArgb(28, 28, 30) : Color.FromArgb(240, 240, 242); } }
        public static Color Text { get { return IsDark ? Color.FromArgb(235, 235, 235) : Color.FromArgb(30, 30, 32); } }
        public static Color SubText { get { return IsDark ? Color.FromArgb(150, 150, 154) : Color.FromArgb(110, 110, 114); } }
        public static Color RowBack { get { return IsDark ? Color.FromArgb(38, 38, 42) : Color.White; } }
        public static Color ControlBack { get { return IsDark ? Color.FromArgb(52, 52, 56) : Color.White; } }
        public static Color Border { get { return IsDark ? Color.FromArgb(68, 68, 72) : Color.FromArgb(210, 210, 214); } }
        public static Color Accent { get { return IsDark ? Color.FromArgb(88, 166, 255) : Color.FromArgb(0, 120, 212); } }
        public static Color AccentText { get { return Color.White; } }

        public static void Toggle() { SettingsStore.IsDark = !IsDark; }

        public static void Apply(Form form)
        {
            if (form == null) return;
            form.BackColor = WindowBack;
            form.ForeColor = Text;
            StyleTree(form);
            UpdateTitleBar(form);
        }

        public static void StyleTree(Control root)
        {
            StyleControl(root);
            foreach (Control c in root.Controls) StyleTree(c);
        }

        // Тёмный/светлый заголовок окна через DWM (Windows 10 19041+, Windows 11).
        public static void UpdateTitleBar(Form form)
        {
            try
            {
                int on = IsDark ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, 20, ref on, 4) != 0)
                {
                    DwmSetWindowAttribute(form.Handle, 19, ref on, 4); // запасной атрибут ранних сборок
                }
            }
            catch { }
        }

        private static void StyleControl(Control c)
        {
            var label = c as Label;
            if (label != null)
            {
                if (string.Equals(label.Tag as string, "line"))
                {
                    label.BackColor = Border;
                    label.ForeColor = Border;
                    return;
                }
                label.ForeColor = string.Equals(label.Tag as string, "sub") ? SubText : Text;
                return;
            }

            var check = c as CheckBox;
            if (check != null) { check.ForeColor = Text; return; }

            var button = c as Button;
            if (button != null)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.UseVisualStyleBackColor = false;
                if (string.Equals(button.Tag as string, "primary"))
                {
                    button.BackColor = Accent;
                    button.ForeColor = AccentText;
                    button.FlatAppearance.BorderColor = Accent;
                }
                else
                {
                    button.FlatAppearance.BorderColor = Border;
                    button.BackColor = ControlBack;
                    button.ForeColor = Text;
                }
                return;
            }

            var combo = c as ComboBox;
            if (combo != null)
            {
                combo.FlatStyle = FlatStyle.Flat;
                combo.BackColor = ControlBack;
                combo.ForeColor = Text;
                return;
            }

            var bar = c as TrackBar;
            if (bar != null) { bar.BackColor = RowBack; return; }

            var pic = c as PictureBox;
            if (pic != null) { pic.BackColor = RowBack; return; }

            var box = c as TextBox;
            if (box != null) { box.BackColor = ControlBack; box.ForeColor = Text; box.BorderStyle = BorderStyle.FixedSingle; return; }

            var row = c as AudioRow;
            if (row != null) { row.BackColor = RowBack; return; }

            var panel = c as Panel;
            if (panel != null) { panel.BackColor = WindowBack; return; }
        }
    }

    // Локализация: язык выбирается в настройках, применяется к панели, настройкам и меню трея.
    public static class Strings
    {
        public static string L(string ru, string en)
        {
            return SettingsStore.Language == "en" ? en : ru;
        }
    }

    // ================= Строка приложения =================

    public class AudioRow : Panel
    {
        public readonly int Pid;
        public readonly string ProcessName;
        public readonly CheckBox SwapCheck;
        private readonly Label _label;
        private readonly PictureBox _pic;
        private readonly TrackBar _volumeBar;
        private readonly ComboBox _combo;
        private readonly Button _resetBtn;
        private AppInfo _app;
        private ISimpleAudioVolume _vol;
        private List<DeviceInfo> _devices;
        private bool _updating;
        public event EventHandler DeviceSelected;
        public event EventHandler ResetClicked;

        public AudioRow(AppInfo app, List<DeviceInfo> devices, string defaultId)
        {
            Pid = app.Pid;
            ProcessName = app.ProcessName;
            _devices = devices;

            Height = 46;
            BackColor = Color.White;
            _app = app;
            _vol = app.VolumeControl;

            SwapCheck = new CheckBox();
            SwapCheck.Size = new Size(20, 20);
            SwapCheck.Location = new Point(8, 13);
            SwapCheck.UseVisualStyleBackColor = true;
            Controls.Add(SwapCheck);

            _pic = new PictureBox();
            _pic.Location = new Point(32, 10);
            _pic.Size = new Size(26, 26);
            _pic.SizeMode = PictureBoxSizeMode.Zoom;
            _pic.BackColor = Color.Transparent;
            if (app.Icon != null) _pic.Image = app.Icon;
            Controls.Add(_pic);

            _label = new Label();
            _label.Text = app.IsActive ? app.ProcessName : app.ProcessName + "  (не играет)";
            _label.Location = new Point(62, 13);
            _label.Size = new Size(124, 20);
            _label.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(_label);

            _volumeBar = new TrackBar();
            _volumeBar.Minimum = 0;
            _volumeBar.Maximum = 100;
            _volumeBar.SmallChange = 5;
            _volumeBar.LargeChange = 10;
            _volumeBar.TickStyle = TickStyle.None;
            _volumeBar.Location = new Point(196, 7);
            _volumeBar.Size = new Size(140, 30);
            _volumeBar.ValueChanged += VolumeChanged;
            Controls.Add(_volumeBar);
            UpdateVolume(app);

            _combo = new ComboBox();
            _combo.DropDownStyle = ComboBoxStyle.DropDownList;
            _combo.Location = new Point(344, 11);
            _combo.Size = new Size(230, 24);
            _combo.SelectedIndexChanged += ComboChanged;
            Controls.Add(_combo);

            _resetBtn = new Button();
            _resetBtn.Text = "⟳";
            _resetBtn.Location = new Point(570, 9);
            _resetBtn.Size = new Size(28, 28);
            _resetBtn.UseVisualStyleBackColor = true;
            _resetBtn.Click += delegate { OnResetClicked(); };
            Controls.Add(_resetBtn);

            FillCombo(defaultId);
            SetSelected(app.DeviceId);
        }

        // Обновляет слайдер громкости из системы; не мешает пользователю,
        // если он в этот момент тянет ползунок.
        public void UpdateVolume(AppInfo app)
        {
            if (app != null)
            {
                _app = app;
                _vol = app.VolumeControl;
            }
            bool dragging = Control.MouseButtons == MouseButtons.Left;
            if (dragging) return;
            _updating = true;
            try
            {
                if (_vol != null)
                {
                    float level;
                    if (_vol.GetMasterVolume(out level) == 0)
                    {
                        int v = Math.Max(0, Math.Min(100, (int)Math.Round(level * 100f)));
                        if (_volumeBar.Value != v) _volumeBar.Value = v;
                    }
                    _volumeBar.Enabled = true;
                }
                else
                {
                    _volumeBar.Enabled = false;
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            finally
            {
                _updating = false;
            }
        }

        private void VolumeChanged(object sender, EventArgs e)
        {
            if (_updating || _vol == null) return;
            try
            {
                Guid ctx = Guid.Empty;
                _vol.SetMasterVolume(_volumeBar.Value / 100f, ref ctx);
            }
            catch { }
        }

        public void AdjustWidth(int width)
        {
            Width = width;
            _combo.Width = Math.Max(80, width - 344 - 40);
            _resetBtn.Location = new Point(width - 34, 9);
            ApplyRounded();
        }

        // Скруглённые углы карточки
        private void ApplyRounded()
        {
            try
            {
                using (System.Drawing.Drawing2D.GraphicsPath path = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    int r = 8;
                    path.AddArc(0, 0, r, r, 180, 90);
                    path.AddArc(Width - r - 1, 0, r, r, 270, 90);
                    path.AddArc(Width - r - 1, Height - r - 1, r, r, 0, 90);
                    path.AddArc(0, Height - r - 1, r, r, 90, 90);
                    path.CloseFigure();
                    Region = new Region(path);
                }
            }
            catch { }
        }

        private void FillCombo(string defaultId)
        {
            _combo.Items.Clear();
            _combo.Items.Add("(системный вывод по умолчанию)");
            foreach (DeviceInfo d in _devices)
            {
                bool isDefault = string.Equals(d.Id, defaultId, StringComparison.OrdinalIgnoreCase);
                _combo.Items.Add(isDefault ? d.Name + "  [по умолчанию]" : d.Name);
            }
        }

        private int IndexOfDevice(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return 0;
            for (int i = 0; i < _devices.Count; i++)
            {
                if (string.Equals(_devices[i].Id, deviceId, StringComparison.OrdinalIgnoreCase)) return i + 1;
            }
            return 0;
        }

        private void SetSelected(string deviceId)
        {
            _updating = true;
            try
            {
                int target = IndexOfDevice(deviceId);
                if (_combo.SelectedIndex != target) _combo.SelectedIndex = target;
            }
            finally
            {
                _updating = false;
            }
        }

        private void ComboChanged(object sender, EventArgs e)
        {
            if (_updating) return;
            int idx = _combo.SelectedIndex;
            if (idx < 0) return;
            if (DeviceSelected != null) DeviceSelected(this, EventArgs.Empty);
        }

        public void ApplySelection()
        {
            int idx = _combo.SelectedIndex;
            if (idx < 0) return;

            AppInfo app = FindAppInfo(Pid);
            if (app == null) return;

            bool ok;
            if (idx == 0)
            {
                ok = AudioCore.Policy.SetDefaultEndPoint(null, Pid) == HRESULT.S_OK;
            }
            else
            {
                ok = AudioCore.Policy.SetDefaultEndPoint(_devices[idx - 1].Id, Pid) == HRESULT.S_OK;
            }
            if (!ok) MessageBox.Show("Не удалось назначить устройство.", "AudioRouter");
        }

        public void ApplyDevice(DeviceInfo device)
        {
            AppInfo app = FindAppInfo(Pid);
            if (app == null) return;
            AudioCore.Policy.SetDefaultEndPoint(device == null ? null : device.Id, Pid);
        }

        public string CurrentDeviceId
        {
            get
            {
                int idx = _combo.SelectedIndex;
                if (idx <= 0) return null;
                return _devices[idx - 1].Id;
            }
        }

        private void OnResetClicked()
        {
            if (ResetClicked != null) ResetClicked(this, EventArgs.Empty);
        }

        private static AppInfo FindAppInfo(int pid)
        {
            // Переназначение работает даже без активной сессии: системе нужен только PID.
            try
            {
                Process p = Process.GetProcessById(pid);
                if (p.HasExited) return null;
                return new AppInfo { Pid = pid, ProcessName = p.ProcessName };
            }
            catch
            {
                return null;
            }
        }
    }

    // ================= Диалог имени профиля =================

    public class PromptForm : Form
    {
        private TextBox _box;

        public PromptForm(string title, string initial)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(320, 96);

            _box = new TextBox();
            _box.Location = new Point(12, 16);
            _box.Size = new Size(296, 22);
            _box.Text = initial;
            Controls.Add(_box);

            Button ok = new Button();
            ok.Text = Strings.L("Сохранить", "Save");
            ok.Location = new Point(150, 54);
            ok.Size = new Size(76, 26);
            ok.DialogResult = DialogResult.OK;
            Controls.Add(ok);

            Button cancel = new Button();
            cancel.Text = Strings.L("Отмена", "Cancel");
            cancel.Location = new Point(232, 54);
            cancel.Size = new Size(76, 26);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        public string Value { get { return _box.Text.Trim(); } }
    }

    // ================= Панель настроек (профили + язык) =================

    public class SettingsPanel : Panel
    {
        private readonly MainForm _main;
        private ComboBox _profileBox;
        private ComboBox _langBox;
        private Button _applyBtn;
        private Button _saveBtn;
        private Button _delBtn;
        private Label _caption;
        private Label _profilesLabel;
        private Label _langLabel;

        public SettingsPanel(MainForm main)
        {
            _main = main;
            Font = new Font("Segoe UI", 9.75F);
            BackColor = Color.Transparent;

            _caption = new Label();
            _caption.Text = Strings.L("ЗАДАЧИ И ПРОФИЛИ", "TASKS & PROFILES");
            _caption.Tag = "sub";
            _caption.Location = new Point(16, 14);
            _caption.Size = new Size(380, 18);
            Controls.Add(_caption);

            _profilesLabel = new Label();
            _profilesLabel.Text = Strings.L("Профили-задачи (Ctrl+Alt+цифра, 1–9):", "Profile tasks (Ctrl+Alt+digit, 1–9):");
            _profilesLabel.Tag = "sub";
            _profilesLabel.Location = new Point(16, 40);
            _profilesLabel.Size = new Size(380, 20);
            Controls.Add(_profilesLabel);

            _profileBox = new ComboBox();
            _profileBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _profileBox.Location = new Point(16, 64);
            _profileBox.Size = new Size(240, 24);
            Controls.Add(_profileBox);

            _applyBtn = new Button();
            _applyBtn.Text = Strings.L("Применить", "Apply");
            _applyBtn.Tag = "primary";
            _applyBtn.Location = new Point(264, 62);
            _applyBtn.Size = new Size(88, 28);
            _applyBtn.Click += delegate { _main.ApplySelectedProfile(); };
            Controls.Add(_applyBtn);

            _saveBtn = new Button();
            _saveBtn.Text = Strings.L("Сохранить…", "Save…");
            _saveBtn.Location = new Point(16, 100);
            _saveBtn.Size = new Size(96, 28);
            _saveBtn.Click += delegate { _main.SaveCurrentLayout(); };
            Controls.Add(_saveBtn);

            _delBtn = new Button();
            _delBtn.Text = Strings.L("Удалить", "Delete");
            _delBtn.Location = new Point(120, 100);
            _delBtn.Size = new Size(88, 28);
            _delBtn.Click += delegate { _main.DeleteSelectedProfile(); };
            Controls.Add(_delBtn);

            Label line = new Label();
            line.Tag = "line";
            line.AutoSize = false;
            line.Location = new Point(16, 148);
            line.Size = new Size(388, 1);
            Controls.Add(line);

            _langLabel = new Label();
            _langLabel.Text = Strings.L("Язык интерфейса:", "Interface language:");
            _langLabel.Tag = "sub";
            _langLabel.Location = new Point(16, 162);
            _langLabel.Size = new Size(380, 20);
            Controls.Add(_langLabel);

            _langBox = new ComboBox();
            _langBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _langBox.Location = new Point(16, 186);
            _langBox.Size = new Size(160, 24);
            _langBox.Items.Add("Русский");
            _langBox.Items.Add("English");
            _langBox.SelectedIndex = SettingsStore.Language == "en" ? 1 : 0;
            _langBox.SelectedIndexChanged += delegate
            {
                if (_langBox.SelectedIndex < 0) return;
                string lang = _langBox.SelectedIndex == 1 ? "en" : "ru";
                if (lang == SettingsStore.Language) return;
                SettingsStore.Language = lang;
                _main.ApplyLanguage();
                RefreshTexts();
            };
            Controls.Add(_langBox);
        }

        public void ReloadProfiles()
        {
            _profileBox.Items.Clear();
            List<Profile> profiles = _main.GetProfiles();
            for (int i = 0; i < profiles.Count && i < 9; i++)
            {
                _profileBox.Items.Add(string.Format("{0}. {1}", i + 1, profiles[i].Name));
            }
        }

        public int SelectedProfileIndex { get { return _profileBox.SelectedIndex; } }

        private void RefreshTexts()
        {
            _caption.Text = Strings.L("ЗАДАЧИ И ПРОФИЛИ", "TASKS & PROFILES");
            _profilesLabel.Text = Strings.L("Профили-задачи (Ctrl+Alt+цифра, 1–9):", "Profile tasks (Ctrl+Alt+digit, 1–9):");
            _applyBtn.Text = Strings.L("Применить", "Apply");
            _saveBtn.Text = Strings.L("Сохранить…", "Save…");
            _delBtn.Text = Strings.L("Удалить", "Delete");
            _langLabel.Text = Strings.L("Язык интерфейса:", "Interface language:");
        }
    }

    // ================= Главная форма =================

    public class MainForm : Form
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x1;
        private const uint MOD_CONTROL = 0x2;
        private const uint MOD_SHIFT = 0x4;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MINIMIZE = 0xF020;
        // пользовательское сообщение «показать окно» для активации уже запущенной копии
        private static readonly uint WM_SHOWWINDOW_MSG = RegisterWindowMessage("AudioRouter.ShowWindow");

        private Panel _listPanel;
        private Button _swapButton;
        private Button _themeBtn;
        private Button _settingsBtn;
        private Label _header;
        private SettingsPanel _settingsPanel;
        public bool SettingsVisible { get { return _settingsPanel != null && _settingsPanel.Visible; } }
        public event Action ProfilesChanged;
        private List<Profile> _profiles;
        private List<DeviceInfo> _devices;
        private string _defaultId;
        private string _lastSignature;
        private readonly Dictionary<int, AudioRow> _rows = new Dictionary<int, AudioRow>();
        private readonly Dictionary<string, bool> _checkedNames = new Dictionary<string, bool>();

        private Timer _timer;
        public Action<string, string> Notify;
        // уведомление о смене темы (значок в трее и иконка окна подстраиваются)
        public Action<bool> ThemeChanged;

        public MainForm(bool startHidden)
        {
            Text = "SoundSplit — маршрутизация звука";
            Font = new Font("Segoe UI", 9.75F);
            Size = new Size(700, 620);
            MinimumSize = new Size(700, 420);
            StartPosition = FormStartPosition.CenterScreen;
            Icon = MakeIcon();

            Label title = new Label();
            title.Text = "SoundSplit";
            title.Font = new Font("Segoe UI", 13F, FontStyle.Bold);
            title.Location = new Point(14, 8);
            title.Size = new Size(300, 28);
            Controls.Add(title);

            _header = new Label();
            _header.Text = Strings.L("ПРИЛОЖЕНИЯ И ЗВУК СЕЙЧАС", "APPS & SOUND NOW");
            _header.Tag = "sub";
            _header.Location = new Point(16, 36);
            _header.Size = new Size(400, 18);
            Controls.Add(_header);

            // шестерёнка переключает вид: список приложений ↔ настройки (профили + язык)
            Button settingsBtn = new Button();
            settingsBtn.Text = "⚙";
            settingsBtn.Tag = "secondary";
            settingsBtn.Location = new Point(ClientSize.Width - 168, 10);
            settingsBtn.Size = new Size(32, 28);
            settingsBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            settingsBtn.Click += delegate { SettingsClicked(); };
            Controls.Add(settingsBtn);
            _settingsBtn = settingsBtn;

            _themeBtn = new Button();
            _themeBtn.Text = AppTheme.IsDark ? Strings.L("◐ Тёмная тема", "◐ Dark theme") : Strings.L("◐ Светлая тема", "◐ Light theme");
            _themeBtn.Location = new Point(ClientSize.Width - 132, 10);
            _themeBtn.Size = new Size(120, 28);
            _themeBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _themeBtn.Click += delegate { AppTheme.Toggle(); ApplyTheme(); };
            Controls.Add(_themeBtn);

            _listPanel = new Panel();
            _listPanel.Location = new Point(12, 58);
            _listPanel.Size = new Size(ClientSize.Width - 24, ClientSize.Height - 116);
            _listPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            _listPanel.AutoScroll = true;
            Controls.Add(_listPanel);

            // панель настроек живёт в том же окне, вместо списка
            _settingsPanel = new SettingsPanel(this);
            _settingsPanel.Location = new Point(12, 58);
            _settingsPanel.Size = new Size(ClientSize.Width - 24, ClientSize.Height - 116);
            _settingsPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            _settingsPanel.Visible = false;
            Controls.Add(_settingsPanel);

            _swapButton = new Button();
            _swapButton.Text = Strings.L("Поменять местами выбранные", "Swap selected apps");
            _swapButton.Tag = "secondary";
            _swapButton.Location = new Point(12, ClientSize.Height - 46);
            _swapButton.Size = new Size(ClientSize.Width - 24, 34);
            _swapButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _swapButton.Enabled = false;
            _swapButton.Click += SwapClicked;
            Controls.Add(_swapButton);

            _profiles = ProfileStore.Load();

            Refresh(true);

            _timer = new Timer();
            _timer.Interval = 1500;
            _timer.Tick += delegate { Refresh(false); };
            _timer.Start();

            RegisterHotkeys();

            if (startHidden) Hide();
            ApplyTheme();
        }

        public void ApplyTheme()
        {
            AppTheme.Apply(this);
            RefreshTexts();
            Icon = AppIcons.BadgeThemeIcon(AppTheme.IsDark);
            if (ThemeChanged != null) ThemeChanged(AppTheme.IsDark);
        }

        // Смена языка: обновляет тексты панели и меню трея.
        public void ApplyLanguage()
        {
            RefreshTexts();
            if (ThemeChanged != null) ThemeChanged(AppTheme.IsDark);
        }

        private void RefreshTexts()
        {
            _header.Text = SettingsVisible
                ? Strings.L("ЗАДАЧИ И ПРОФИЛИ", "TASKS & PROFILES")
                : Strings.L("ПРИЛОЖЕНИЯ И ЗВУК СЕЙЧАС", "APPS & SOUND NOW");
            _themeBtn.Text = AppTheme.IsDark ? Strings.L("◐ Тёмная тема", "◐ Dark theme") : Strings.L("◐ Светлая тема", "◐ Light theme");
            _swapButton.Text = Strings.L("Поменять местами выбранные", "Swap selected apps");
            Text = Strings.L("SoundSplit — маршрутизация звука", "SoundSplit — audio routing");
        }

        private Icon MakeIcon()
        {
            Icon ico = AppIcons.AppIcon();
            if (ico != null) return ico;

            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0, 122, 204)))
                {
                    g.FillRectangle(b, 4, 12, 8, 8);
                }
                using (Pen p = new Pen(Color.FromArgb(0, 122, 204), 3f))
                {
                    g.DrawArc(p, 8, 8, 16, 16, -60, 120);
                    g.DrawArc(p, 13, 4, 26, 24, -60, 120);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        // ---------- Обновление списка ----------

        private void Refresh(bool force)
        {
            try
            {
                _devices = AudioCore.GetDevices();
                _defaultId = AudioCore.DefaultDeviceId();
                List<AppInfo> apps = AudioCore.GetApps();

                var sb = new System.Text.StringBuilder();
                foreach (AppInfo a in apps)
                {
                    sb.Append(a.Pid).Append('|').Append(a.ProcessName).Append('|')
                      .Append(a.DeviceId ?? "-").Append(';');
                }
                foreach (DeviceInfo d in _devices) sb.Append(d.Id).Append('|').Append(d.Name).Append(';');
                sb.Append(_defaultId ?? "-");
                string signature = sb.ToString();

                if (force || signature != _lastSignature)
                {
                    _lastSignature = signature;
                    RebuildRows(apps);
                }

                // громкость в уже существующих строках обновляется каждый тик
                foreach (AppInfo a in apps)
                {
                    AudioRow row;
                    if (_rows.TryGetValue(a.Pid, out row)) row.UpdateVolume(a);
                }

                UpdateSwapButton();
            }
            catch (Exception ex)
            {
                Log.Write("[refresh] error", ex);
            }
        }

        private void RebuildRows(List<AppInfo> apps)
        {
            foreach (Control c in _listPanel.Controls) c.Dispose();
            _listPanel.Controls.Clear();
            _rows.Clear();

            int inner = _listPanel.ClientSize.Width - 12;
            int y = 6;

            if (apps.Count == 0)
            {
                Label empty = new Label();
                empty.Text = "Пока никто не играет звук.\nЗапустите игру/плеер — строка появится автоматически.";
                empty.Location = new Point(10, 60);
                empty.Size = new Size(inner - 20, 80);
                empty.ForeColor = AppTheme.SubText;
                empty.TextAlign = ContentAlignment.MiddleCenter;
                _listPanel.Controls.Add(empty);
                return;
            }

            foreach (AppInfo app in apps)
            {
                var row = new AudioRow(app, _devices, _defaultId);
                row.Location = new Point(6, y);
                row.AdjustWidth(inner - 12);
                bool wasChecked;
                if (_checkedNames.TryGetValue(app.ProcessName, out wasChecked)) row.SwapCheck.Checked = wasChecked;
                row.SwapCheck.CheckedChanged += delegate { SaveChecks(); UpdateSwapButton(); };
                row.DeviceSelected += delegate { row.ApplySelection(); SaveChecks(); };
                row.ResetClicked += delegate { row.ApplyDevice(null); Refresh(true); };

                _listPanel.Controls.Add(row);
                _rows[app.Pid] = row;
                y += 50;
            }
            AppTheme.StyleTree(_listPanel);
            Log.Write("[rows] built=" + apps.Count);
        }

        private void SaveChecks()
        {
            _checkedNames.Clear();
            foreach (KeyValuePair<int, AudioRow> kv in _rows)
            {
                _checkedNames[kv.Value.ProcessName] = kv.Value.SwapCheck.Checked;
            }
        }

        private List<AudioRow> CheckedRows()
        {
            var result = new List<AudioRow>();
            foreach (AudioRow row in _rows.Values)
            {
                if (row.SwapCheck.Checked) result.Add(row);
            }
            return result;
        }

        private void UpdateSwapButton()
        {
            _swapButton.Enabled = CheckedRows().Count == 2;
            // неактивная кнопка приглушается, чтобы не спорила с интерфейсом
            _swapButton.ForeColor = _swapButton.Enabled ? AppTheme.Text : AppTheme.SubText;
        }

        private void SwapClicked(object sender, EventArgs e)
        {
            List<AudioRow> selected = CheckedRows();
            if (selected.Count != 2) return;
            SwapRows(selected[0], selected[1]);
            Refresh(true);
        }

        private void SwapRows(AudioRow a, AudioRow b)
        {
            string devA = AudioCore.Policy.GetDefaultEndPoint(a.Pid);
            if (string.IsNullOrEmpty(devA)) devA = _defaultId;
            string devB = AudioCore.Policy.GetDefaultEndPoint(b.Pid);
            if (string.IsNullOrEmpty(devB)) devB = _defaultId;

            if (devA == null || devB == null)
            {
                MessageBox.Show("Не удалось определить текущие устройства.", "SoundSplit");
                return;
            }
            if (string.Equals(devA, devB, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("Оба приложения уже играют на одном устройстве.", "SoundSplit");
                return;
            }

            AudioCore.Policy.SetDefaultEndPoint(devB, a.Pid);
            AudioCore.Policy.SetDefaultEndPoint(devA, b.Pid);
        }

        // ---------- Профили ----------

        public List<Profile> GetProfiles()
        {
            return _profiles;
        }

        private void SettingsClicked()
        {
            bool showSettings = !_settingsPanel.Visible;
            _settingsPanel.Visible = showSettings;
            _listPanel.Visible = !showSettings;
            _swapButton.Visible = !showSettings;
            _settingsBtn.Text = showSettings ? "✕" : "⚙";
            if (showSettings) _settingsPanel.ReloadProfiles();
            RefreshTexts();
        }

        public void ApplySelectedProfile()
        {
            int idx = _settingsPanel.SelectedProfileIndex;
            if (idx < 0)
            {
                MessageBox.Show(Strings.L("Выберите профиль в списке.", "Select a profile first."), "SoundSplit");
                return;
            }
            ApplyProfile(_profiles[idx]);
        }

        public void ApplyProfile(Profile profile)
        {
            if (profile == null) return;
            List<AppInfo> apps = AudioCore.GetApps();
            int applied = 0;

            foreach (ProfileItem item in profile.Items)
            {
                foreach (AppInfo app in apps)
                {
                    if (string.Equals(app.ProcessName, item.ProcessName, StringComparison.OrdinalIgnoreCase))
                    {
                        // устройство из профиля должно существовать
                        DeviceInfo dev = FindDeviceById(item.DeviceId);
                        if (dev != null)
                        {
                            if (AudioCore.Policy.SetDefaultEndPoint(dev.Id, app.Pid) == HRESULT.S_OK) applied++;
                        }
                        break;
                    }
                }
            }
            Refresh(true);
            if (Notify != null)
            {
                string msg = SettingsStore.Language == "en"
                    ? string.Format("Profile \"{0}\": assigned {1} apps.", profile.Name, applied)
                    : string.Format("Профиль «{0}»: назначено {1} приложений.", profile.Name, applied);
                Notify("SoundSplit", msg);
            }
        }

        private DeviceInfo FindDeviceById(string deviceId)
        {
            foreach (DeviceInfo d in _devices)
            {
                if (string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase)) return d;
            }
            return null;
        }

        public void SaveCurrentLayout()
        {
            List<AppInfo> apps = AudioCore.GetApps();
            if (apps.Count == 0)
            {
                MessageBox.Show(Strings.L("Сейчас никто не играет звук — сохранять нечего.", "No app is playing sound right now — nothing to save."), "SoundSplit");
                return;
            }

            string suggested = Strings.L("Задача ", "Task ") + (_profiles.Count + 1);
            PromptForm prompt = new PromptForm(Strings.L("Название профиля", "Profile name"), suggested);
            AppTheme.Apply(prompt);
            if (prompt.ShowDialog(this) != DialogResult.OK) return;
            if (prompt.Value.Length == 0) return;

            var profile = new Profile { Name = prompt.Value };
            foreach (AppInfo app in apps)
            {
                string deviceId = AudioCore.Policy.GetDefaultEndPoint(app.Pid);
                if (string.IsNullOrEmpty(deviceId)) deviceId = _defaultId;
                if (deviceId != null)
                {
                    profile.Items.Add(new ProfileItem { ProcessName = app.ProcessName, DeviceId = deviceId });
                }
            }

            // хоткеи Ctrl+Alt+1..9 работают только для первых девяти профилей
            if (_profiles.Count >= 9) _profiles.RemoveAt(0);
            _profiles.Add(profile);
            ProfileStore.Save(_profiles);
            ProfilesUpdated();
        }

        public void DeleteSelectedProfile()
        {
            int idx = _settingsPanel.SelectedProfileIndex;
            if (idx < 0 || idx >= _profiles.Count) return;
            _profiles.RemoveAt(idx);
            ProfileStore.Save(_profiles);
            ProfilesUpdated();
        }

        private void ProfilesUpdated()
        {
            _settingsPanel.ReloadProfiles();
            if (ProfilesChanged != null) ProfilesChanged();
        }

        // ---------- Хоткеи ----------

        private void RegisterHotkeys()
        {
            // id 0: показать/скрыть панель (буква A)
            RegisterSeq(0, 0x41);
            // id 1..9: применить профиль (цифры 1..9)
            for (int i = 1; i <= 9; i++)
            {
                RegisterSeq(i, (uint)(0x30 + i));
            }
        }

        private void RegisterSeq(int id, uint vk)
        {
            // если основная комбинация занята другой программой — пробуем запасные
            uint[] mods = new uint[] { MOD_CONTROL | MOD_ALT, MOD_CONTROL | MOD_SHIFT, MOD_ALT | MOD_SHIFT };
            foreach (uint m in mods)
            {
                if (RegisterHotKey(Handle, id, m, vk)) return;
            }
        }

        protected override void WndProc(ref Message m)
        {
            // сворачивание = уход в трей: перехватываем команду ДО минимизации,
            // тогда окно просто исчезает с панели задач, не появляясь свёрнутым
            if (m.Msg == WM_SYSCOMMAND && (m.WParam.ToInt32() & 0xFFF0) == SC_MINIMIZE)
            {
                Hide();
                return;
            }
            // вторая копия программы просит показать окно первой
            if (m.Msg == WM_SHOWWINDOW_MSG)
            {
                if (!Visible) Show();
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                return;
            }
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == 0)
                {
                    if (Visible) Hide(); else { Show(); Activate(); }
                    return;
                }
                if (id >= 1 && id <= _profiles.Count)
                {
                    ApplyProfile(_profiles[id - 1]);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        // ---------- Поведение окна ----------

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized)
            {
                // сворачивание = уход в трей: окно исчезает из панели задач
                Hide();
                WindowState = FormWindowState.Normal; // чтобы следующий Show() развернул окно
                return;
            }
            if (_listPanel == null) return; // окно ещё в конструкторе — список не создан
            int inner = _listPanel.ClientSize.Width - 8;
            foreach (Control c in _listPanel.Controls)
            {
                var row = c as AudioRow;
                if (row != null) row.AdjustWidth(inner - 4);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        // показать окно уже запущенной копии (вызывается вторым процессом)
        internal static void BroadcastShow()
        {
            try { PostMessage((IntPtr)0xFFFF, WM_SHOWWINDOW_MSG, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }

    // ================= Контекст приложения (трей) =================

    public class TrayContext : ApplicationContext
    {
        private NotifyIcon _tray;
        private MainForm _form;
        private ToolStripMenuItem _profilesMenu;
        private ToolStripMenuItem _openItem;
        private ToolStripMenuItem _settingsItem;
        private ToolStripMenuItem _autostartItem;
        private ToolStripMenuItem _darkItem;
        private ToolStripMenuItem _aboutItem;
        private ToolStripMenuItem _exitItem;

        public TrayContext()
        {
            Icon icon = MakeIcon();
            _form = new MainForm(WasStartedHidden());
            _form.Icon = icon;
            _form.Notify = ShowBalloon;

            _tray = new NotifyIcon();
            _tray.Icon = icon;
            _tray.Text = "SoundSplit — маршрутизация звука";
            _tray.Visible = true;
            // при смене темы или языка значок и меню трея обновляются
            _form.ThemeChanged = delegate(bool dark)
            {
                _tray.Icon = AppIcons.BadgeThemeIcon(dark);
                UpdateMenuTexts(dark);
            };
            _tray.Icon = AppIcons.BadgeThemeIcon(AppTheme.IsDark);

            ContextMenuStrip menu = new ContextMenuStrip();

            _openItem = new ToolStripMenuItem(Strings.L("Панель маршрутизации", "Routing panel"));
            _openItem.Font = new Font(_openItem.Font, FontStyle.Bold);
            _openItem.Click += delegate { ShowForm(); };
            menu.Items.Add(_openItem);

            menu.Items.Add(new ToolStripSeparator());

            _profilesMenu = new ToolStripMenuItem(Strings.L("Задачи (профили)", "Tasks (profiles)"));
            menu.Items.Add(_profilesMenu);

            menu.Items.Add(new ToolStripSeparator());

            _settingsItem = new ToolStripMenuItem(Strings.L("Системные настройки звука…", "System sound settings…"));
            _settingsItem.Click += delegate
            {
                try { Process.Start("ms-settings:sound"); }
                catch { Process.Start("control.exe", "mmsys.cpl"); }
            };
            menu.Items.Add(_settingsItem);

            _autostartItem = new ToolStripMenuItem(Strings.L("Запускать с Windows", "Start with Windows"));
            _autostartItem.CheckOnClick = true;
            _autostartItem.Checked = IsAutostart();
            _autostartItem.Click += delegate { SetAutostart(_autostartItem.Checked); };
            menu.Items.Add(_autostartItem);

            _darkItem = new ToolStripMenuItem(AppTheme.IsDark ? Strings.L("◐ Тёмная тема", "◐ Dark theme") : Strings.L("◐ Светлая тема", "◐ Light theme"));
            _darkItem.CheckOnClick = true;
            _darkItem.Checked = AppTheme.IsDark;
            _darkItem.Click += delegate
            {
                if (AppTheme.IsDark == _darkItem.Checked) return; // уже в нужном состоянии
                AppTheme.Toggle();
                _form.ApplyTheme();
            };
            menu.Opening += delegate { _darkItem.Checked = AppTheme.IsDark; };
            menu.Items.Add(_darkItem);

            menu.Items.Add(new ToolStripSeparator());

            _aboutItem = new ToolStripMenuItem(Strings.L("Справка", "Help"));
            _aboutItem.Click += delegate { ShowForm(); MessageBox.Show(
                Strings.L(
                    "Панель маршрутизации звука.\n\n" +
                    "• Выберите в строке приложения устройство — звук переключится сразу.\n" +
                    "• Отметьте два приложения галочками и нажмите «Поменять местами».\n" +
                    "• Сохраните раскладку как «задачу» и переключайте её:\n" +
                    "   Ctrl+Alt+1 … Ctrl+Alt+9; Ctrl+Alt+A — показать панель.\n" +
                    "   Если комбинация занята другой программой, работают запасные:\n" +
                    "   Ctrl+Shift+… и Alt+Shift+…\n\n" +
                    "Настройки общие с системными «Громкость приложений\nи настройки устройств».",
                    "Audio routing panel.\n\n" +
                    "• Pick a device in an app row — sound switches instantly.\n" +
                    "• Tick two apps and press \"Swap selected\".\n" +
                    "• Save your layout as a \"task\" and switch it with:\n" +
                    "   Ctrl+Alt+1 … Ctrl+Alt+9; Ctrl+Alt+A — show the panel.\n" +
                    "   If a shortcut is taken, fallbacks are used:\n" +
                    "   Ctrl+Shift+… and Alt+Shift+…\n\n" +
                    "Settings are shared with the system \"App volume\nand device preferences\"."),
                "SoundSplit");
            };
            menu.Items.Add(_aboutItem);

            menu.Items.Add(new ToolStripSeparator());

            _exitItem = new ToolStripMenuItem(Strings.L("Выход", "Exit"));
            _exitItem.Click += delegate
            {
                _tray.Visible = false;
                Application.Exit();
            };
            menu.Items.Add(_exitItem);

            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += delegate { ShowForm(); };

            UpdateProfilesMenu();
        }

        private void UpdateMenuTexts(bool dark)
        {
            _openItem.Text = Strings.L("Панель маршрутизации", "Routing panel");
            _profilesMenu.Text = Strings.L("Задачи (профили)", "Tasks (profiles)");
            _settingsItem.Text = Strings.L("Системные настройки звука…", "System sound settings…");
            _autostartItem.Text = Strings.L("Запускать с Windows", "Start with Windows");
            _darkItem.Text = dark ? Strings.L("◐ Тёмная тема", "◐ Dark theme") : Strings.L("◐ Светлая тема", "◐ Light theme");
            _aboutItem.Text = Strings.L("Справка", "Help");
            _exitItem.Text = Strings.L("Выход", "Exit");
            // всплывающая надпись у значка в трее тоже переводится
            _tray.Text = Strings.L("SoundSplit — маршрутизация звука", "SoundSplit — audio routing");
        }

        private void ShowBalloon(string title, string text)
        {
            try { _tray.BalloonTipTitle = title; _tray.BalloonTipText = text; _tray.ShowBalloonTip(2500); }
            catch { }
        }

        private static bool WasStartedHidden()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                foreach (string a in args) if (string.Equals(a, "--hidden", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }
            return false;
        }

        private void ShowForm()
        {
            _form.Show();
            _form.Activate();
        }

        private void UpdateProfilesMenu()
        {
            _profilesMenu.DropDownItems.Clear();
            var profiles = ProfileStore.Load();
            if (profiles.Count == 0)
            {
                var empty = new ToolStripMenuItem(Strings.L("(нет профилей — сохраните их в настройках)", "(no profiles — save one in Settings)"));
                empty.Enabled = false;
                _profilesMenu.DropDownItems.Add(empty);
                return;
            }
            for (int i = 0; i < profiles.Count; i++)
            {
                Profile p = profiles[i];
                string shortcut = i < 9 ? string.Format(" (Ctrl+Alt+{0})", i + 1) : "";
                var item = new ToolStripMenuItem(p.Name + shortcut);
                Profile captured = p;
                item.Click += delegate { _form.ApplyProfile(captured); };
                _profilesMenu.DropDownItems.Add(item);
            }
        }

        private static bool IsAutostart()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return key != null && key.GetValue("AudioRouter") != null;
                }
            }
            catch { return false; }
        }

        private static void SetAutostart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable) key.SetValue("AudioRouter", "\"" + Application.ExecutablePath + "\" --hidden");
                    else if (key.GetValue("AudioRouter") != null) key.DeleteValue("AudioRouter");
                }
            }
            catch { }
        }

        private Icon MakeIcon()
        {
            Icon ico = AppIcons.AppIcon();
            if (ico != null) return ico;

            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0, 122, 204)))
                {
                    g.FillRectangle(b, 4, 12, 8, 8);
                }
                using (Pen p = new Pen(Color.FromArgb(0, 122, 204), 3f))
                {
                    g.DrawArc(p, 8, 8, 16, 16, -60, 120);
                    g.DrawArc(p, 13, 4, 26, 24, -60, 120);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }

    // ---------------- Точка входа ----------------

    internal static class Program
    {
        private static string GetRealBuild()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k == null) return "?";
                    object b = k.GetValue("CurrentBuildNumber");
                    object ubr = k.GetValue("UBR");
                    return (b == null ? "?" : b.ToString()) + (ubr == null ? "" : "." + ubr);
                }
            }
            catch { return "?"; }
        }

        private static System.Threading.Mutex _singleInstance;

        [STAThread]
        private static void Main()
        {
            if (!AudioCore.Policy.IsAvailable)
            {
                MessageBox.Show("Функция маршрутизации звука недоступна.\nНужна Windows 10 (сборка 1809+) или Windows 11.",
                    "AudioRouter", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // один экземпляр: если программа уже запущена — показать её окно и закрыть вторую копию
            bool createdNew;
            _singleInstance = new System.Threading.Mutex(true, "Local\\AudioRouter.SingleInstance", out createdNew);
            if (!createdNew)
            {
                MainForm.BroadcastShow();
                return;
            }

            Log.Write("[start] policy available; osreport=" + Environment.OSVersion.Version.Build + " realbuild=" + GetRealBuild());

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayContext());
        }
    }
}
