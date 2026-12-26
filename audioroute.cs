// audioroute.cs — разделение звука приложений по устройствам вывода в Windows
//
// Что умеет:
//   audioroute devices                 - список устройств вывода (колонки, наушники и т.д.)
//   audioroute apps                    - список приложений с активным звуком и их текущий вывод
//   audioroute set <PID|имя> <N|имя>   - направить звук приложения на устройство
//   audioroute swap <A> <B>            - поменять два приложения местами
//   audioroute reset <PID|имя>         - вернуть приложению системный вывод по умолчанию
//   audioroute help                    - справка
//
// Пример: игра "main.exe" играет в колонки, а музыка в наушники:
//   audioroute apps
//   audioroute set game.exe 2
//   audioroute set spotify 1
//   audioroute swap game.exe spotify.exe    (поменять их местами)
//
// Требования: Windows 10 (1809+) или Windows 11; .NET Framework 4.x (уже в системе).
// Работает через недокументированный, но широко используемый COM-интерфейс
// Windows.Media.Internal.AudioPolicyConfig — тот же механизм, что у EarTrumpet
// и встроенных настроек Windows "Громкость приложений и настройки устройств".
//
// Формат: C# 5 (собирается штатным csc.exe без Visual Studio).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AudioRoute
{
    // ---------------- Перечисления ----------------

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
        E_NOINTERFACE = 0x80004002,
        ERROR_NOT_FOUND = 0x80070490
    }

    // ---------------- Interop: свойства устройств ----------------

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
        // выравниваем общий размер структуры до 16 байт (как у native PROPVARIANT)
        [FieldOffset(12)] public int tail;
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
        // PKEY_Device_FriendlyName
        public static readonly PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            pid = (UIntPtr)14
        };
    }

    // ---------------- Interop: устройства вывода (MMDeviceAPI) ----------------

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

    // ---------------- Interop: аудиосессии приложений ----------------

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

    // Полная vtable IAudioSessionControl + IAudioSessionControl2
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

    // ---------------- Interop: AudioPolicyConfig (перенаправление вывода приложения) ----------------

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

    // Windows 11 21H2 и новее (IID отличается)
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

            Combase.CoInitializeEx(IntPtr.Zero, 0x2 /*APARTMENTTHREADED*/);

            Guid iid = _isWin11 ? typeof(IAudioPolicyConfig21H2).GUID : typeof(IAudioPolicyConfigDownlevel).GUID;
            object factory;
            Combase.RoGetActivationFactory("Windows.Media.Internal.AudioPolicyConfig", ref iid, out factory);
            _factory = factory;
        }

        private static string GenerateDeviceId(string deviceId)
        {
            return MMDEVAPI_TOKEN + deviceId + DEVINTERFACE_AUDIO_RENDER;
        }

        private static string UnpackDeviceId(string deviceId)
        {
            if (deviceId == null) return null;
            if (deviceId.StartsWith(MMDEVAPI_TOKEN)) deviceId = deviceId.Substring(MMDEVAPI_TOKEN.Length);
            if (deviceId.EndsWith(DEVINTERFACE_AUDIO_RENDER)) deviceId = deviceId.Substring(0, deviceId.Length - DEVINTERFACE_AUDIO_RENDER.Length);
            return deviceId;
        }

        private HRESULT CallSet(uint processId, ERole role, IntPtr hstring)
        {
            if (_isWin11)
            {
                return ((IAudioPolicyConfig21H2)_factory).SetPersistedDefaultAudioEndpoint(processId, EDataFlow.eRender, role, hstring);
            }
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

        // Назначить приложению устройство вывода (deviceId = long-форма "{0.0.0.00000000}.{GUID}", null = сброс)
        public HRESULT SetDefaultEndPoint(string deviceId, int processId)
        {
            Ensure();
            IntPtr hstring = IntPtr.Zero;
            try
            {
                if (!string.IsNullOrEmpty(deviceId))
                {
                    string str = GenerateDeviceId(deviceId);
                    Combase.WindowsCreateString(str, (uint)str.Length, out hstring);
                }
                HRESULT hr = CallSet((uint)processId, ERole.eMultimedia, hstring);
                if (hr == HRESULT.S_OK)
                {
                    hr = CallSet((uint)processId, ERole.eConsole, hstring);
                }
                return hr;
            }
            finally
            {
                if (hstring != IntPtr.Zero) Combase.WindowsDeleteString(hstring);
            }
        }

        // Прочитать назначенное приложению устройство (null = системный вывод по умолчанию)
        public string GetDefaultEndPoint(int processId)
        {
            try
            {
                Ensure();
                return CallGet((uint)processId, ERole.eMultimedia | ERole.eConsole);
            }
            catch
            {
                return null;
            }
        }
    }

    // ---------------- Модель ----------------

    public class DeviceInfo
    {
        public string Id;     // long-форма: {0.0.0.00000000}.{GUID}
        public string Name;   // человекочитаемое имя
        public override string ToString() { return Name; }
    }

    public class AppInfo
    {
        public int Pid;
        public string ProcessName;
        public string DeviceId;   // назначенное приложению устройство (null = по умолчанию)
        public bool IsActive;     // true — играет прямо сейчас
        public override string ToString() { return ProcessName + " (" + Pid + ")"; }
    }

    public static class Program
    {
        private static IMMDeviceEnumerator _enumerator;
        private static AudioPolicyConfig _policy;

        private static IMMDeviceEnumerator Enumer
        {
            get
            {
                if (_enumerator == null) _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
                return _enumerator;
            }
        }

        private static AudioPolicyConfig Policy
        {
            get
            {
                if (_policy == null) _policy = new AudioPolicyConfig();
                return _policy;
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }

            try
            {
                string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";

                if (cmd == "help" || cmd == "--help" || cmd == "-h" || cmd == "/?")
                {
                    PrintHelp();
                    return 0;
                }

                if (!Policy.IsAvailable)
                {
                    Console.WriteLine("ERROR: эта функция Windows недоступна.");
                    Console.WriteLine("Нужна Windows 10 (сборка 1809 и новее) или Windows 11.");
                    return 2;
                }

                switch (cmd)
                {
                    case "devices": return CmdDevices();
                    case "apps": return CmdApps();
                    case "set": return CmdSet(args);
                    case "swap": return CmdSwap(args);
                    case "reset": return CmdReset(args);
                    default:
                        Console.WriteLine("Неизвестная команда: " + cmd);
                        PrintHelp();
                        return 1;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("ОШИБКА: " + ex.Message);
                return 3;
            }
        }

        // ---------- Команды ----------

        private static List<DeviceInfo> GetDevices()
        {
            var result = new List<DeviceInfo>();
            IMMDeviceCollection col = Enumer.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active);
            uint n = col.GetCount();
            for (uint i = 0; i < n; i++)
            {
                IMMDevice dev = col.Item(i);
                result.Add(new DeviceInfo { Id = dev.GetId(), Name = GetDeviceName(dev) });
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
                int hr = store.GetValue(ref key, out pv);
                if (hr == 0 && pv.varType == VarEnum.VT_LPWSTR && pv.pwszVal != IntPtr.Zero)
                {
                    return Marshal.PtrToStringUni(pv.pwszVal);
                }
            }
            catch { }
            return "(без имени)";
        }

        private static string DefaultDeviceId()
        {
            IMMDevice dev = Enumer.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia);
            return dev == null ? null : dev.GetId();
        }

        // Собирает список приложений с активным звуком (по всем устройствам вывода)
        private static List<AppInfo> GetApps(List<DeviceInfo> devices)
        {
            var seen = new Dictionary<int, AppInfo>();
            var defaultId = SafeDefaultDeviceId();

            foreach (DeviceInfo dev in devices)
            {
                try
                {
                    IMMDevice device = Enumer.GetDevice(dev.Id);
                    object mgrObj;
                    Guid iid = typeof(IAudioSessionManager2).GUID;
                    device.Activate(ref iid, 0x1 /*CLSCTX_INPROC_SERVER*/, IntPtr.Zero, out mgrObj);
                    IAudioSessionManager2 mgr = (IAudioSessionManager2)mgrObj;

                    IAudioSessionEnumerator sessions = mgr.GetSessionEnumerator();
                    int count;
                    int hrCount = sessions.GetCount(out count);
                    if (hrCount != 0)
                    {
                        Console.Error.WriteLine("[sessions] " + dev.Name + " GetCount hr=0x" + ((uint)hrCount).ToString("X8"));
                        continue;
                    }
                    for (int i = 0; i < count; i++)
                    {
                        IAudioSessionControl2 ctl;
                        try { ctl = (IAudioSessionControl2)sessions.GetSession(i); }
                        catch { continue; }

                        try
                        {
                            AudioSessionState state;
                            ctl.GetState(out state);
                            if (state == AudioSessionState.Expired) continue;

                            if (ctl.IsSystemSoundsSession() == HRESULT.S_OK) continue;

                            uint pidRaw;
                            int hr = ctl.GetProcessId(out pidRaw);
                            if (hr != 0 || pidRaw == 0) continue;
                            int pid = (int)pidRaw;
                            if (pid == Process.GetCurrentProcess().Id) continue;
                            if (seen.ContainsKey(pid)) continue;

                            string procName;
                            try { procName = Process.GetProcessById(pid).ProcessName; }
                            catch { procName = "pid_" + pid; }

                            seen[pid] = new AppInfo
                            {
                                Pid = pid,
                                ProcessName = procName,
                                DeviceId = dev.Id,
                                IsActive = state == AudioSessionState.Active
                            };
                        }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine("[session] item " + i + " error " + ex.GetType().Name + ": " + ex.Message);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[device] " + dev.Name + " error " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            // текущее per-app назначение (может отличаться от устройства, на котором сессия была создана)
            foreach (AppInfo app in seen.Values)
            {
                string assigned = Policy.GetDefaultEndPoint(app.Pid);
                if (!string.IsNullOrEmpty(assigned)) app.DeviceId = assigned;
            }

            var list = new List<AppInfo>(seen.Values);
            list.Sort(delegate(AppInfo a, AppInfo b) { return string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        private static string SafeDefaultDeviceId()
        {
            try { return DefaultDeviceId(); } catch { return null; }
        }

        private static string DescribeDevice(string deviceId, List<DeviceInfo> devices, string defaultId)
        {
            if (string.IsNullOrEmpty(deviceId)) return "по умолчанию";
            if (deviceId == defaultId) return "по умолчанию (" + NameOf(deviceId, devices) + ")";
            return NameOf(deviceId, devices);
        }

        private static string NameOf(string deviceId, List<DeviceInfo> devices)
        {
            foreach (DeviceInfo d in devices)
            {
                if (string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase)) return d.Name;
            }
            return deviceId != null ? ShortId(deviceId) : "?";
        }

        private static string ShortId(string deviceId)
        {
            int idx = deviceId.LastIndexOf('{');
            return idx >= 0 ? deviceId.Substring(idx) : deviceId;
        }

        private static int CmdDevices()
        {
            List<DeviceInfo> devices = GetDevices();
            string defaultId = SafeDefaultDeviceId();
            Console.WriteLine("Устройства вывода:");
            for (int i = 0; i < devices.Count; i++)
            {
                string mark = string.Equals(devices[i].Id, defaultId, StringComparison.OrdinalIgnoreCase) ? "  <- системный вывод по умолчанию" : "";
                Console.WriteLine(string.Format("  [{0}] {1}{2}", i + 1, devices[i].Name, mark));
                Console.WriteLine("        id: " + devices[i].Id);
            }
            return 0;
        }

        private static int CmdApps()
        {
            List<DeviceInfo> devices = GetDevices();
            List<AppInfo> apps = GetApps(devices);
            string defaultId = SafeDefaultDeviceId();
            if (apps.Count == 0)
            {
                Console.WriteLine("Аудиосессий нет. Включите звук в игре/плеере/браузере и повторите.");
                return 0;
            }
            Console.WriteLine("Приложения со звуком (и те, что играли в этой сессии Windows):");
            foreach (AppInfo app in apps)
            {
                string mark = app.IsActive ? "" : "  (не играет)";
                Console.WriteLine(string.Format("  [{0,6}] {1,-24} -> {2}{3}", app.Pid, app.ProcessName, DescribeDevice(app.DeviceId, devices, defaultId), mark));
            }
            Console.WriteLine();
            Console.WriteLine("Пример: audioroute set " + apps[0].Pid + " 1");
            return 0;
        }

        private static AppInfo FindApp(string target, List<AppInfo> apps)
        {
            int pid;
            if (int.TryParse(target, out pid))
            {
                foreach (AppInfo app in apps) if (app.Pid == pid) return app;
                return null;
            }
            string lower = target.Trim().ToLowerInvariant();
            if (lower.EndsWith(".exe")) lower = lower.Substring(0, lower.Length - 4);
            List<AppInfo> matches = new List<AppInfo>();
            foreach (AppInfo app in apps)
            {
                if (app.ProcessName.ToLowerInvariant().Contains(lower)) matches.Add(app);
            }
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1)
            {
                Console.WriteLine("Нашлось несколько приложений, уточните PID:");
                foreach (AppInfo app in matches) Console.WriteLine("  [" + app.Pid + "] " + app.ProcessName);
                return null;
            }
            return null;
        }

        private static DeviceInfo FindDevice(string target, List<DeviceInfo> devices)
        {
            int idx;
            if (int.TryParse(target, out idx))
            {
                if (idx >= 1 && idx <= devices.Count) return devices[idx - 1];
                Console.WriteLine("Нет устройства с номером " + idx + " (доступно: " + devices.Count + "). Смотрите: audioroute devices");
                return null;
            }
            string lower = target.Trim().ToLowerInvariant();
            List<DeviceInfo> matches = new List<DeviceInfo>();
            foreach (DeviceInfo d in devices)
            {
                if (d.Name.ToLowerInvariant().Contains(lower)) matches.Add(d);
            }
            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1)
            {
                Console.WriteLine("Нашлось несколько устройств, уточните номер (audioroute devices):");
                foreach (DeviceInfo d in matches) Console.WriteLine("  " + d.Name);
                return null;
            }
            Console.WriteLine("Устройство \"" + target + "\" не найдено. Смотрите: audioroute devices");
            return null;
        }

        private static int CmdSet(string[] args)
        {
            if (args.Length < 3) { Console.WriteLine("Формат: audioroute set <PID|имя_процесса> <N|имя_устройства>"); return 1; }

            List<DeviceInfo> devices = GetDevices();
            List<AppInfo> apps = GetApps(devices);
            AppInfo app = FindApp(args[1], apps);
            if (app == null)
            {
                Console.WriteLine("Приложение \"" + args[1] + "\" не найдено среди играющих. Смотрите: audioroute apps");
                return 1;
            }
            DeviceInfo dev = FindDevice(args[2], devices);
            if (dev == null) return 1;

            HRESULT hr = Policy.SetDefaultEndPoint(dev.Id, app.Pid);
            if (hr == HRESULT.S_OK)
            {
                Console.WriteLine("Готово: " + app.ProcessName + " -> " + dev.Name);
                return 0;
            }
            Console.WriteLine(string.Format("Не удалось назначить (HRESULT 0x{0:X8}).", (uint)hr));
            return 2;
        }

        private static int CmdReset(string[] args)
        {
            if (args.Length < 2) { Console.WriteLine("Формат: audioroute reset <PID|имя_процесса>"); return 1; }

            List<DeviceInfo> devices = GetDevices();
            List<AppInfo> apps = GetApps(devices);
            AppInfo app = FindApp(args[1], apps);
            if (app == null)
            {
                Console.WriteLine("Приложение \"" + args[1] + "\" не найдено среди играющих. Смотрите: audioroute apps");
                return 1;
            }

            HRESULT hr = Policy.SetDefaultEndPoint(null, app.Pid);
            if (hr == HRESULT.S_OK)
            {
                Console.WriteLine("Готово: " + app.ProcessName + " снова играет на системном выводе по умолчанию.");
                return 0;
            }
            Console.WriteLine(string.Format("Не удалось сбросить (HRESULT 0x{0:X8}).", (uint)hr));
            return 2;
        }

        private static int CmdSwap(string[] args)
        {
            if (args.Length < 3) { Console.WriteLine("Формат: audioroute swap <приложение1> <приложение2>"); return 1; }

            List<DeviceInfo> devices = GetDevices();
            List<AppInfo> apps = GetApps(devices);
            AppInfo a = FindApp(args[1], apps);
            AppInfo b = FindApp(args[2], apps);
            if (a == null || b == null) return 1;
            if (a.Pid == b.Pid) { Console.WriteLine("Это одно и то же приложение."); return 1; }

            string defaultId = SafeDefaultDeviceId();
            string devA = Policy.GetDefaultEndPoint(a.Pid);
            if (string.IsNullOrEmpty(devA)) devA = defaultId;
            string devB = Policy.GetDefaultEndPoint(b.Pid);
            if (string.IsNullOrEmpty(devB)) devB = defaultId;

            if (devA == null || devB == null)
            {
                Console.WriteLine("Не удалось определить текущие устройства. Задайте их сначала через audioroute set.");
                return 2;
            }
            if (string.Equals(devA, devB, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Оба приложения уже играют на одном устройстве — менять нечего.");
                return 0;
            }

            HRESULT h1 = Policy.SetDefaultEndPoint(devB, a.Pid);
            if (h1 != HRESULT.S_OK) { Console.WriteLine(string.Format("Не удалось переназначить {0} (0x{1:X8}).", a.ProcessName, (uint)h1)); return 2; }
            HRESULT h2 = Policy.SetDefaultEndPoint(devA, b.Pid);
            if (h2 != HRESULT.S_OK) { Console.WriteLine(string.Format("Не удалось переназначить {0} (0x{1:X8}).", b.ProcessName, (uint)h2)); return 2; }

            Console.WriteLine("Готово: " + a.ProcessName + " -> " + NameOf(devB, devices) + ", " + b.ProcessName + " -> " + NameOf(devA, devices));
            return 0;
        }

        private static void PrintHelp()
        {
            Console.WriteLine("audioroute — маршрутизация звука приложений по устройствам вывода.");
            Console.WriteLine();
            Console.WriteLine("Команды:");
            Console.WriteLine("  devices                          - список устройств вывода");
            Console.WriteLine("  apps                             - приложения с активным звуком и их вывод");
            Console.WriteLine("  set <PID|имя> <N|имя_устройства> - направить звук приложения на устройство");
            Console.WriteLine("  swap <A> <B>                     - поменять вывод двух приложений местами");
            Console.WriteLine("  reset <PID|имя>                  - вернуть приложению системный вывод");
            Console.WriteLine("  help                             - эта справка");
            Console.WriteLine();
            Console.WriteLine("Пример (игра на колонки, музыка в наушники):");
            Console.WriteLine("  audioroute apps");
            Console.WriteLine("  audioroute set game.exe 1");
            Console.WriteLine("  audioroute set spotify 2");
            Console.WriteLine();
            Console.WriteLine("Примечание: приложение должно уже играть звук (быть в списке apps).");
        }
    }
}
