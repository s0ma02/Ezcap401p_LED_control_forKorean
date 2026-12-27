// EZCAP 401P 도우미 (ezcap401p.exe)
// ezcap 401P (USB VID 32ED / PID 0401) 설정 프로그램.
// 제조사 UVC Multi-Tool의 기능(영상 정보, 오디오 음량, LED 모드, HDCP, EDID)을 한국어로 옮기고
// LED 자동 꺼짐을 더했어요. 펌웨어 업데이트는 제조사 프로그램을 열어서 해요.
//
// 장치 접근은 제조사 SDK(RTICE_SDK_x86.dll + RTK_IO_x86.dll)를 그대로 써요. 두 DLL은 exe 옆에 있어야 하고,
// 없으면 처음 실행할 때 제조사 툴(UVC Multi-Tool) exe 안에서 꺼내 저장해요.
// 함수 사용법은 제조사 툴(V3.6.9)의 호출 방식을 그대로 따라 했어요.
//   LED MCU: I2C 버스 3, 주소 0x3A (제조사 툴은 0x0D를 써서 동작하지 않음). 레지스터 0x03 = HDMI IN, 0x04 = RUN, 0x30 = MCU id.
//            0x01 = LED 켜기(1)/끄기(0). 0이면 어떤 모양도 안 보이고, 신호 없을 때의 하얀 깜빡임도 꺼져요.
//            0x03, 0x04는 저장되지만 0x01은 PC를 껐다 켜면 1로 돌아와요. 그래서 켤 때마다 앱이 다시 꺼 줘야 해요.
//   라인 입력: I2C 버스 0, 주소 0x1B, 레지스터 0x0F (값이 작을수록 큼).
//
// 실행 인자: --tray  (창 없이 트레이로 시작)
//           --exit  (실행 중인 프로그램 종료)
//           --probe (장치 값을 읽기만 해서 probe.txt로 저장)
//           --updated (업데이트한 뒤 스스로 다시 켤 때 붙여요. LED를 켜지 않고 시작)
//
// 빌드: csc -nologo -codepage:65001 -target:winexe -platform:x86 -optimize -win32icon:app.ico -r:System.Windows.Forms.dll -r:System.Drawing.dll -out:ezcap401p.exe ezcap401p.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("EZCAP 401P Helper")]
[assembly: AssemblyDescription("Unofficial Korean control app for the ezcap 401P capture card")]
[assembly: AssemblyProduct("EZCAP 401P Helper")]
[assembly: AssemblyCopyright("Copyright (c) 2026 s0ma02 (MIT License)")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]
[assembly: AssemblyInformationalVersion("1.2.0")]

static class Log {
    static string path;
    static readonly object gate = new object();
    public static void Init(string dir) {
        path = Path.Combine(dir, "ezcap401p.log");
        try { if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path); } catch { }
    }
    public static void W(string s) {
        lock (gate) {
            try { File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + s + Environment.NewLine, Encoding.UTF8); } catch { }
        }
    }
}

// ---------------------------------------------------------------- 제조사 SDK 바인딩
static class Sdk {
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryW(string p);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int Fn0();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int FnSetDevice(int a, int b, int vid, int pid);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int FnGetMcu(byte bus, byte addr, ushort wlen, byte[] wbuf, ushort rlen, byte[] rbuf);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int FnSendMcu(byte bus, byte addr, ushort len, byte[] buf);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int FnBuf(byte[] buf);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int FnInt(int v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int FnStr(byte[] buf, int size, out int len);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int FnTable(byte idx, byte[] buf, ushort len);

    public static Fn0 initialize, openPort, closePort, uninitialize;
    public static FnSetDevice setDevice;
    public static FnGetMcu getMcu;
    public static FnSendMcu sendMcu;
    public static FnBuf getCable, getStable, getSource, getTiming, getAudioRate, getHdcpMode;
    public static FnInt setHdcp;
    public static FnBuf getMixer, setMixer, getAdc, getHdmiVol, getHpOut, setHpOut, getHpMute;
    public static FnInt setAdc, setHdmiVol, setHpMute;
    public static FnBuf getEdidDefault, getCustomerVer;
    public static FnInt setEdidDefault;
    public static FnTable getEdidTable;
    public static FnStr getName, getSerial;

    static T F<T>(IntPtr h, string n) where T : class {
        IntPtr p = GetProcAddress(h, n);
        if (p == IntPtr.Zero) throw new Exception("SDK에 " + n + " 함수가 없어요");
        return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
    }

    public static void Load(string dir) {
        if (LoadLibraryW(Path.Combine(dir, "RTK_IO_x86.dll")) == IntPtr.Zero)
            throw new Exception("RTK_IO_x86.dll을 불러오지 못했어요 (" + Marshal.GetLastWin32Error() + ")");
        IntPtr h = LoadLibraryW(Path.Combine(dir, "RTICE_SDK_x86.dll"));
        if (h == IntPtr.Zero) throw new Exception("RTICE_SDK_x86.dll을 불러오지 못했어요 (" + Marshal.GetLastWin32Error() + ")");
        initialize = F<Fn0>(h, "initialize");
        openPort = F<Fn0>(h, "openPort");
        closePort = F<Fn0>(h, "closePort");
        uninitialize = F<Fn0>(h, "uninitialize");
        setDevice = F<FnSetDevice>(h, "setDevice");
        getMcu = F<FnGetMcu>(h, "AT_System_Get_ExternalMCU_cmd");
        sendMcu = F<FnSendMcu>(h, "AT_System_Send_ExternalMCU_cmd");
        getCable = F<FnBuf>(h, "AT_HdmiRX_Get_Cable_Connect");
        getStable = F<FnBuf>(h, "AT_HdmiRX_Get_VideoStable");
        getSource = F<FnBuf>(h, "AT_Get_Current_Input_Source");
        getTiming = F<FnBuf>(h, "AT_HdmiRX_GetRawTimingInfo");
        getAudioRate = F<FnBuf>(h, "AT_Audio_Get_HdmiRX_AudioSamplingRate");
        getHdcpMode = F<FnBuf>(h, "AT_Hdmi_Get_HDCP_Mode");
        setHdcp = F<FnInt>(h, "AT_SetHDMI_HDCP_OnOff");
        getMixer = F<FnBuf>(h, "AT_Audio_Get_UacOut2_MixerSource");
        setMixer = F<FnBuf>(h, "AT_Audio_Set_UacOut2_MixerSource");
        getAdc = F<FnBuf>(h, "AT_Audio_Get_ADC_VolumeGain");
        setAdc = F<FnInt>(h, "AT_Audio_Set_ADC_VolumeGain");
        getHdmiVol = F<FnBuf>(h, "AT_Audio_Get_HdmiDPRX_VolumeGain");
        setHdmiVol = F<FnInt>(h, "AT_Audio_Set_HdmiDPRX_VolumeGain");
        getHpOut = F<FnBuf>(h, "AT_Audio_Get_HPOUTgain");
        setHpOut = F<FnBuf>(h, "AT_Audio_Set_HPOUTgain");
        getHpMute = F<FnBuf>(h, "AT_Audio_Get_DACHP_Mute");
        setHpMute = F<FnInt>(h, "AT_Audio_Set_DACHP_Mute");
        getEdidDefault = F<FnBuf>(h, "AT_EDID_Flash_Get_Default_table");
        setEdidDefault = F<FnInt>(h, "AT_EDID_Flash_Set_Default_table");
        getEdidTable = F<FnTable>(h, "AT_EDID_Flash_Get_table");
        getCustomerVer = F<FnBuf>(h, "AT_Get_Customer_Ver");
        getName = F<FnStr>(h, "AT_Get_UVC_Name");
        getSerial = F<FnStr>(h, "AT_USB_Get_SerialNum");
    }
}

// ---------------------------------------------------------------- 제조사 툴 exe에서 SDK DLL 꺼내기
// UVC Multi-Tool exe는 두 DLL을 "DLL" 종류의 리소스로 품고 있어요(V3.6.9 기준 151, 153번).
// 저장소에는 제조사 파일을 넣지 않고, 처음 실행할 때 사용자의 제조사 툴에서 꺼내 exe 옆에 저장해요.
static class VendorDll {
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryExW(string p, IntPtr f, uint flags);
    [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr h);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "FindResourceW")] static extern IntPtr FindResourceId(IntPtr h, IntPtr name, string type);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "FindResourceW")] static extern IntPtr FindResourceName(IntPtr h, string name, string type);
    [DllImport("kernel32")] static extern uint SizeofResource(IntPtr h, IntPtr res);
    [DllImport("kernel32")] static extern IntPtr LoadResource(IntPtr h, IntPtr res);
    [DllImport("kernel32")] static extern IntPtr LockResource(IntPtr data);
    delegate bool EnumNameProc(IntPtr h, IntPtr type, IntPtr name, IntPtr param);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool EnumResourceNamesW(IntPtr h, string type, EnumNameProc cb, IntPtr param);
    const uint LOAD_LIBRARY_AS_DATAFILE = 0x2, LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;

    public static readonly string[] Names = { "RTK_IO_x86.dll", "RTICE_SDK_x86.dll" };

    public static bool Present(string dir) {
        foreach (string n in Names) if (!File.Exists(Path.Combine(dir, n))) return false;
        return true;
    }

    // 성공하면 null, 실패하면 이유를 돌려줘요.
    public static string Extract(string vendorExe, string dir) {
        IntPtr h = LoadLibraryExW(vendorExe, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
        if (h == IntPtr.Zero) return "파일을 열지 못했어요 (" + Marshal.GetLastWin32Error() + ")";
        try {
            List<object> ids = new List<object>();
            EnumNameProc cb = delegate (IntPtr hm, IntPtr t, IntPtr n, IntPtr p) {
                if ((long)n < 0x10000) ids.Add(n); else ids.Add(Marshal.PtrToStringUni(n));
                return true;
            };
            EnumResourceNamesW(h, "DLL", cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            Dictionary<string, byte[]> found = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (object id in ids) {
                IntPtr r = id is IntPtr ? FindResourceId(h, (IntPtr)id, "DLL") : FindResourceName(h, (string)id, "DLL");
                if (r == IntPtr.Zero) continue;
                uint size = SizeofResource(h, r);
                IntPtr p = LockResource(LoadResource(h, r));
                if (p == IntPtr.Zero || size < 1024) continue;
                byte[] b = new byte[size];
                Marshal.Copy(p, b, 0, (int)size);
                string name = PeExportName(b);
                if (name == null) continue;
                foreach (string n in Names) if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) found[n] = b;
            }
            foreach (string n in Names)
                if (!found.ContainsKey(n)) return "이 파일에서 " + n + "을(를) 찾지 못했어요. 제조사의 UVC Multi-Tool exe가 맞는지 확인해 주세요.";
            foreach (string n in Names) File.WriteAllBytes(Path.Combine(dir, n), found[n]);
            return null;
        } catch (Exception e) {
            return e.Message;
        } finally {
            FreeLibrary(h);
        }
    }

    // PE 파일의 내보내기(export) 표에 적힌 DLL 이름
    static string PeExportName(byte[] b) {
        try {
            if (b.Length < 0x40 || b[0] != 'M' || b[1] != 'Z') return null;
            int pe = BitConverter.ToInt32(b, 0x3c);
            if (pe <= 0 || pe + 24 > b.Length || BitConverter.ToUInt32(b, pe) != 0x4550) return null;
            int nsec = BitConverter.ToUInt16(b, pe + 6), optsz = BitConverter.ToUInt16(b, pe + 20);
            int opt = pe + 24;
            bool plus = BitConverter.ToUInt16(b, opt) == 0x20b;
            uint expRva = BitConverter.ToUInt32(b, opt + (plus ? 112 : 96));
            if (expRva == 0) return null;
            int secs = opt + optsz;
            int eo = RvaToOffset(b, secs, nsec, expRva);
            if (eo < 0) return null;
            int no = RvaToOffset(b, secs, nsec, BitConverter.ToUInt32(b, eo + 12));
            if (no < 0) return null;
            int end = no;
            while (end < b.Length && b[end] != 0) end++;
            return Encoding.ASCII.GetString(b, no, end - no);
        } catch { return null; }
    }

    static int RvaToOffset(byte[] b, int secs, int nsec, uint rva) {
        for (int i = 0; i < nsec; i++) {
            int s = secs + i * 40;
            uint vsz = BitConverter.ToUInt32(b, s + 8), va = BitConverter.ToUInt32(b, s + 12);
            uint rsz = BitConverter.ToUInt32(b, s + 16), raw = BitConverter.ToUInt32(b, s + 20);
            if (rva >= va && rva < va + Math.Max(vsz, rsz)) {
                long o = (long)rva - va + raw;
                return o < b.Length ? (int)o : -1;
            }
        }
        return -1;
    }
}

class VideoInfo {
    public int Source = -1, Cable = -1, Stable = -1, AudioRate = -1;
    public bool TimingOk, Interlaced;
    public int Width, Height, Hdr, Depth, Space, Hdcp;
    public double Hz;
    public byte[] Raw;
}

class AudioState {
    public int Mixer = -1, Mic = -1, LineIn = -1, LineOut = -1, Hdmi = -1;
}

class EdidEntry {
    public int Index;
    public byte[] Table;
    public string Label;
    public override string ToString() { return Label; }
}

// ---------------------------------------------------------------- 장치 함수 (작업 스레드에서만 호출)
static class Dev {
    public const int VID = 0x32ED, PID = 0x0401;
    const byte LED_BUS = 3, LED_ADDR = 0x3A;
    const byte LINEIN_BUS = 0, LINEIN_ADDR = 0x1B, LINEIN_REG = 0x0F;
    public static readonly int[] AudioMax = { 47, 31, 62, 103 };   // 마이크, 라인 입력, 라인 출력, HDMI
    static bool opened, inited;
    public static bool LedOk;

    public static bool Open(int timeoutMs, out string err) {
        err = null;
        int r = Sdk.initialize();
        if (r != 0) { err = "initialize " + r; return false; }
        inited = true;
        Stopwatch sw = Stopwatch.StartNew();
        while (true) {
            r = Sdk.setDevice(0, 0, VID, PID);
            if (r == 0) break;
            if (sw.ElapsedMilliseconds > timeoutMs) { err = "장치를 찾지 못했어요 (" + r + ")"; return false; }
            Thread.Sleep(500);
        }
        r = Sdk.openPort();
        if (r != 0) { err = "openPort " + r; return false; }
        opened = true;
        int id = LedRead(0x30);
        LedOk = id == 1 || id == 2;
        if (!LedOk) Log.W("LED MCU 확인 실패 (reg0x30=" + id + ")");
        return true;
    }

    public static void Close() {
        try { if (opened) Sdk.closePort(); } catch { }
        try { if (inited) Sdk.uninitialize(); } catch { }
        opened = inited = false;
        LedOk = false;
    }

    static int S16(byte[] b) { return (short)(b[0] | (b[1] << 8)); }
    static int U16(byte[] b) { return b[0] | (b[1] << 8); }
    static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

    // ---- LED
    public static int LedRead(int reg) {
        byte[] w = new byte[4]; w[0] = (byte)reg;
        byte[] o = new byte[8];
        int r = Sdk.getMcu(LED_BUS, LED_ADDR, 1, w, 1, o);
        return r == 0 ? o[0] : -1;
    }

    public static bool LedSet(int reg, int val) {
        if (reg != 1 && reg != 3 && reg != 4) throw new ArgumentException("reg");
        if (val < 0 || val > (reg == 1 ? 1 : 6)) throw new ArgumentException("val");
        if (LedRead(reg) == val) return true;   // 같은 값이면 다시 쓰지 않음
        for (int i = 0; i < 3; i++) {
            int r = Sdk.sendMcu(LED_BUS, LED_ADDR, 5, new byte[] { (byte)reg, (byte)val, 0, 0, 0 });
            Thread.Sleep(30);
            int back = LedRead(reg);
            if (r == 0 && back == val) return true;
            Log.W(string.Format("LED reg0x{0:X2}={1} 시도 {2}: ret={3} readback={4}", reg, val, i + 1, r, back));
            Thread.Sleep(200);
        }
        return false;
    }

    // ---- HDMI 상태: 1 = 신호 안정, 0 = 신호 없음, -1 = 오류
    public static int Signal(out int cable) {
        cable = -1;
        byte[] c = new byte[8], s = new byte[8];
        if (Sdk.getCable(c) != 0) return -1;
        if (Sdk.getStable(s) != 0) return -1;
        cable = (int)BitConverter.ToUInt32(c, 0);
        return BitConverter.ToUInt32(s, 0) == 1 ? 1 : 0;
    }

    public static VideoInfo ReadVideo() {
        VideoInfo v = new VideoInfo();
        byte[] b = new byte[8];
        if (Sdk.getSource(b) == 0) v.Source = b[0];
        int cable;
        v.Stable = Signal(out cable);
        v.Cable = cable;
        if (v.Source != 1) {
            byte[] t = new byte[64];
            if (Sdk.getTiming(t) == 0) {
                v.TimingOk = true;
                v.Raw = t;
                v.Interlaced = (t[0] & 1) != 0;
                v.Height = t[6] | (t[7] << 8);
                v.Width = t[8] | (t[9] << 8);
                if (v.Interlaced) v.Height *= 2;
                v.Hz = (t[14] | (t[15] << 8)) / 100.0;
                v.Hdr = t[0x12];
                v.Depth = t[0x18];
                v.Space = t[0x19];
                v.Hdcp = t[0x1d];
            }
        }
        b = new byte[8];
        if (Sdk.getAudioRate(b) == 0) v.AudioRate = b[0];
        return v;
    }

    // ---- 오디오 (제조사 툴의 슬라이더 값 그대로: 0 = 꺼짐)
    public static AudioState ReadAudio() {
        AudioState a = new AudioState();
        byte[] mx = new byte[4];
        if (Sdk.getMixer(mx) != 0) return a;
        int mixer = U16(mx);
        a.Mixer = mixer;
        byte[] g = new byte[4];
        if (Sdk.getAdc(g) == 0) a.Mic = (mixer & 1) != 0 ? Clamp(S16(g) + 0x11, 0, AudioMax[0]) : 0;
        if ((mixer & 2) == 0) a.LineIn = 0;
        else {
            int v = LineInReg();
            a.LineIn = v < 0 ? -1 : Clamp(0x1f - v, 0, AudioMax[1]);
        }
        g = new byte[4];
        if (Sdk.getHpOut(g) == 0) {
            int hp = Clamp(S16(g) + 0x32, 0, AudioMax[2]);
            byte[] m = new byte[4];
            if (Sdk.getHpMute(m) == 0) a.LineOut = m[0] == 1 ? 0 : hp;
        }
        g = new byte[4];
        if (Sdk.getHdmiVol(g) == 0) a.Hdmi = (mixer & 4) != 0 ? Clamp(S16(g) + 0x49, 0, AudioMax[3]) : 0;
        return a;
    }

    public static int LineInReg() {
        byte[] w = new byte[4]; w[0] = LINEIN_REG;
        byte[] o = new byte[8];
        int r = Sdk.getMcu(LINEIN_BUS, LINEIN_ADDR, 1, w, 2, o);
        if (r != 0 || o[0] == 0xff) return -1;
        return o[0];
    }

    // ch: 0 마이크, 1 라인 입력, 2 라인 출력, 3 HDMI. 실패하면 이유를, 성공하면 null을 돌려줘요.
    public static string SetAudio(int ch, int val) {
        val = Clamp(val, 0, AudioMax[ch]);
        int r;
        if (ch == 2) {
            byte[] m = new byte[4];
            if (Sdk.getHpMute(m) != 0) return "라인 출력 음소거 상태를 읽지 못했어요";
            if (val == 0 && m[0] == 0) { r = Sdk.setHpMute(1); if (r != 0) return "라인 출력 음소거 실패 (" + r + ")"; }
            else if (val != 0 && m[0] == 1) { r = Sdk.setHpMute(0); if (r != 0) return "라인 출력 음소거 해제 실패 (" + r + ")"; }
            short gain = (short)(val - 0x32);
            r = Sdk.setHpOut(new byte[] { (byte)gain, (byte)(gain >> 8), 0, 0 });
            return r == 0 ? null : "라인 출력 음량 설정 실패 (" + r + ")";
        }
        byte[] mx = new byte[4];
        if (Sdk.getMixer(mx) != 0) return "오디오 믹서 상태를 읽지 못했어요";
        int mixer = U16(mx);
        int bit = ch == 0 ? 1 : ch == 1 ? 2 : 4;
        int want = val == 0 ? (mixer & ~bit) : (mixer | bit);
        if (want != mixer) {
            r = Sdk.setMixer(new byte[] { (byte)want, (byte)(want >> 8), 0, 0 });
            if (r != 0) return "오디오 믹서 설정 실패 (" + r + ")";
        }
        if (val == 0) return null;
        if (ch == 0) r = Sdk.setAdc(val - 0x11);
        else if (ch == 3) r = Sdk.setHdmiVol(val - 0x49);
        else {
            byte reg = (byte)(0x1f - val);
            r = Sdk.sendMcu(LINEIN_BUS, LINEIN_ADDR, 3, new byte[] { LINEIN_REG, reg, reg, 0 });
        }
        return r == 0 ? null : "음량 설정 실패 (" + r + ")";
    }

    // ---- HDCP: 0 = 꺼짐, 1 = 켜짐
    public static int HdcpMode() {
        byte[] b = new byte[8];
        return Sdk.getHdcpMode(b) == 0 ? b[0] : -1;
    }
    public static bool SetHdcp(bool on) { return Sdk.setHdcp(on ? 1 : 0) == 0; }

    // ---- EDID
    public static int EdidDefault() {
        byte[] b = new byte[8];
        return Sdk.getEdidDefault(b) == 0 ? b[0] : -1;
    }
    public static byte[] EdidTable(int idx) {
        byte[] b = new byte[256];
        return Sdk.getEdidTable((byte)idx, b, 256) == 0 ? b : null;
    }
    public static bool SetEdidDefault(int idx) { return Sdk.setEdidDefault(idx) == 0; }

    // ---- 장치 정보
    static string Str(Sdk.FnStr f) {
        byte[] b = new byte[64];
        int len;
        if (f(b, 64, out len) != 0 || len < 1 || len > 63) return null;
        return Encoding.UTF8.GetString(b, 0, len).TrimEnd('\0', ' ');
    }
    public static string Name() { return Str(Sdk.getName); }
    public static string Serial() { return Str(Sdk.getSerial); }
    public static byte[] CustomerVerRaw() {
        byte[] b = new byte[0x100];
        return Sdk.getCustomerVer(b) == 0 ? b : null;
    }
    public static string FwVersion() {
        byte[] b = CustomerVerRaw();
        if (b == null || b[0] == 0) return null;
        int n = 0;
        while (n < 0x80 && b[n] != 0) n++;
        return Encoding.ASCII.GetString(b, 0, n).Trim();
    }
}

// ---------------------------------------------------------------- EDID 해석
static class Edid {
    public static bool Valid(byte[] t) {
        if (t == null || t.Length < 128) return false;
        byte[] h = { 0, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0 };
        for (int i = 0; i < 8; i++) if (t[i] != h[i]) return false;
        int s = 0;
        for (int i = 0; i < 128; i++) s += t[i];
        return (s & 0xff) == 0;
    }

    public static string Name(byte[] t) {
        for (int d = 54; d <= 108; d += 18) {
            if (t[d] == 0 && t[d + 1] == 0 && t[d + 3] == 0xFC) {
                StringBuilder sb = new StringBuilder();
                for (int i = d + 5; i < d + 18 && t[i] != 0x0A; i++) sb.Append((char)t[i]);
                return sb.ToString().Trim();
            }
        }
        return null;
    }

    public static int MaxVfreq(byte[] t) {
        for (int d = 54; d <= 108; d += 18)
            if (t[d] == 0 && t[d + 1] == 0 && t[d + 3] == 0xFD) return t[d + 6] + ((t[d + 4] & 2) != 0 ? 255 : 0);
        return 0;
    }

    static string Dtd(byte[] t, int o) {
        int clk = t[o] | (t[o + 1] << 8);
        if (clk == 0) return null;
        int ha = t[o + 2] | ((t[o + 4] & 0xF0) << 4), hb = t[o + 3] | ((t[o + 4] & 0x0F) << 8);
        int va = t[o + 5] | ((t[o + 7] & 0xF0) << 4), vb = t[o + 6] | ((t[o + 7] & 0x0F) << 8);
        bool il = (t[o + 17] & 0x80) != 0;
        if (ha + hb == 0 || va + vb == 0) return null;
        double hz = clk * 10000.0 / ((ha + hb) * (double)(va + vb));
        if (il) { va *= 2; hz *= 2; }
        return ha + "x" + va + (il ? "i" : "") + "@" + Math.Round(hz);
    }

    // 블록 0과 CTA 확장 블록의 상세 타이밍 목록
    public static List<string> Timings(byte[] t) {
        List<string> list = new List<string>();
        for (int d = 54; d <= 108; d += 18) { string s = Dtd(t, d); if (s != null) list.Add(s); }
        if (t.Length >= 256 && t[126] > 0 && t[128] == 0x02) {
            int start = t[130];
            if (start >= 4) for (int o = 128 + start; o + 18 <= 255; o += 18) { string s = Dtd(t, o); if (s == null) break; list.Add(s); }
        }
        return list;
    }

    public static string Summary(byte[] t) {
        List<string> tm = Timings(t);
        string name = Name(t);
        int maxV = MaxVfreq(t);
        StringBuilder sb = new StringBuilder();
        if (!string.IsNullOrEmpty(name)) sb.Append(name);
        if (tm.Count > 0) sb.Append(sb.Length > 0 ? ", " : "").Append("기본 ").Append(tm[0]);
        if (maxV > 0) sb.Append(sb.Length > 0 ? ", " : "").Append("최대 ").Append(maxV).Append("Hz");
        return sb.ToString();
    }

    public static string Hex(byte[] t, int n) {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < n && i < t.Length; i++) {
            if (i % 16 == 0) sb.Append(Environment.NewLine).Append(i.ToString("X3")).Append(":");
            sb.Append(' ').Append(t[i].ToString("X2"));
        }
        return sb.ToString();
    }
}

// ---------------------------------------------------------------- LED 설정
// Sec 배열 번호는 HDMI 상태예요: 0 = 신호 없음, 1 = 신호 있음
// 신호가 없을 때 장치는 HDMI IN/RUN 모양과 상관없이 하얗게 깜빡여요(레지스터 0x01이 1일 때).
// 그래서 신호 없을 때는 그 깜빡임을 켤지(NoSignalBlink)만 고르고, 모양(Hdmi, Run)은 신호 있을 때 쓰여요.
class LedConfig {
    public const int NoSignal = 0, Signal = 1;
    public bool Auto, NoSignalBlink;
    public int Hdmi, Run;
    public int[] Sec = new int[2];
}

// ---------------------------------------------------------------- 설정 파일
class Settings {
    public const int MaxLedSeconds = 3600;
    public bool LedAuto = true;
    // 기본값은 공장 모양: 신호 없을 때 하얀 깜빡임 2분, 신호 있을 때 HDMI IN 파랑 숨쉬기 + RUN 무지개 5초
    public bool LedNoSignalBlink = true;
    public int LedHdmi = 2, LedRun = 2;
    public int[] LedSec = { 120, 5 };
    public bool CloseToTray = true, AutoRefresh = true, TrayTipShown = false;
    public string VendorTool = "";
    public bool AutoUpdate = true;
    public string SkipVersion = "";   // 설치했다가 켜지지 않아 되돌린 버전. 자동으로는 다시 설치하지 않아요.
    string path;

    public static Settings Load(string dir) {
        Settings s = new Settings();
        s.path = Path.Combine(dir, "settings.ini");
        bool hasBlink = false;
        int oldNoSignalMode = -1;
        try {
            if (File.Exists(s.path)) foreach (string line in File.ReadAllLines(s.path, Encoding.UTF8)) {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                int n;
                bool isNum = int.TryParse(v, out n);
                switch (k) {
                    case "ledAuto": s.LedAuto = v == "1"; break;
                    // 예전 버전의 키(ledSeconds, ledModeHdmi, ledModeRun)는 "신호 있을 때" 설정으로 그대로 읽어요.
                    case "ledSeconds": if (isNum && n >= 1 && n <= MaxLedSeconds) s.LedSec[1] = n; break;
                    case "ledModeHdmi": if (isNum && n >= 0 && n <= 2) s.LedHdmi = n; break;
                    case "ledModeRun": if (isNum && n >= 0 && n <= 6) s.LedRun = n; break;
                    case "ledNoSignalSeconds": if (isNum && n >= 1 && n <= MaxLedSeconds) s.LedSec[0] = n; break;
                    case "ledNoSignalBlink": s.LedNoSignalBlink = v == "1"; hasBlink = true; break;
                    // v1.1.0의 키: 신호 없을 때 두 모양을 모두 꺼짐으로 했으면 깜빡임 끔으로 옮겨요.
                    case "ledNoSignalModeHdmi":
                    case "ledNoSignalModeRun": if (isNum) oldNoSignalMode = Math.Max(oldNoSignalMode, n); break;
                    case "closeToTray": s.CloseToTray = v == "1"; break;
                    case "autoRefresh": s.AutoRefresh = v == "1"; break;
                    case "trayTipShown": s.TrayTipShown = v == "1"; break;
                    case "vendorTool": s.VendorTool = v; break;
                    case "autoUpdate": s.AutoUpdate = v == "1"; break;
                    case "skipVersion": s.SkipVersion = v; break;
                }
            }
        } catch (Exception e) { Log.W("설정 읽기 실패: " + e.Message); }
        if (!hasBlink && oldNoSignalMode == 0) s.LedNoSignalBlink = false;
        return s;
    }

    public void Save() {
        try {
            File.WriteAllLines(path, new string[] {
                "ledAuto=" + (LedAuto ? 1 : 0),
                "ledSeconds=" + LedSec[1],
                "ledModeHdmi=" + LedHdmi,
                "ledModeRun=" + LedRun,
                "ledNoSignalSeconds=" + LedSec[0],
                "ledNoSignalBlink=" + (LedNoSignalBlink ? 1 : 0),
                "closeToTray=" + (CloseToTray ? 1 : 0),
                "autoRefresh=" + (AutoRefresh ? 1 : 0),
                "trayTipShown=" + (TrayTipShown ? 1 : 0),
                "vendorTool=" + VendorTool,
                "autoUpdate=" + (AutoUpdate ? 1 : 0),
                "skipVersion=" + SkipVersion,
            }, Encoding.UTF8);
        } catch (Exception e) { Log.W("설정 저장 실패: " + e.Message); }
    }

    public LedConfig Led() {
        return new LedConfig { Auto = LedAuto, NoSignalBlink = LedNoSignalBlink, Hdmi = LedHdmi, Run = LedRun, Sec = (int[])LedSec.Clone() };
    }
}

// ---------------------------------------------------------------- 업데이트: GitHub 릴리스 확인, 내려받기, 교체
class UpdateInfo {
    public Version Ver;
    public string Url, Sha256;
    public long Size;
}

static class Updater {
    const string Api = "https://api.github.com/repos/s0ma02/Ezcap401p_LED_control_forKorean/releases/latest";
    const string AssetPrefix = "https://github.com/s0ma02/Ezcap401p_LED_control_forKorean/releases/download/";
    const string AssetName = "ezcap401p.exe";
    const string Product = "EZCAP 401P Helper";
    const long MaxSize = 20 * 1024 * 1024;

    public static Version Current { get { return Three(typeof(Updater).Assembly.GetName().Version); } }
    static Version Three(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }

    static string NewPath(string exe) { return exe + ".new"; }
    static string OldPath(string exe) { return exe + ".old"; }

    static HttpWebResponse Get(string url) {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;   // TLS 1.2 (.NET 4.0에는 이름이 없어요)
        HttpWebRequest q = (HttpWebRequest)WebRequest.Create(url);
        q.UserAgent = "ezcap401p-helper/" + Current;
        q.Timeout = 15000;
        q.ReadWriteTimeout = 30000;
        return (HttpWebResponse)q.GetResponse();
    }

    // 새 버전이 있으면 그 정보를, 이미 최신이면 null을 돌려줘요. 확인하지 못하면 예외를 던져요.
    public static UpdateInfo Check() {
        string json;
        using (HttpWebResponse r = Get(Api))
        using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
        Dictionary<string, object> rel = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
        if (rel == null) throw new Exception("릴리스 정보를 읽지 못했어요");
        Version v;
        if (!Version.TryParse(Str(rel, "tag_name").TrimStart('v'), out v)) throw new Exception("버전 이름을 읽지 못했어요");
        v = Three(v);
        if (v <= Current) return null;
        object list;
        object[] assets = rel.TryGetValue("assets", out list) ? list as object[] : null;
        if (assets != null) foreach (object o in assets) {
            Dictionary<string, object> a = o as Dictionary<string, object>;
            if (a == null || Str(a, "name") != AssetName) continue;
            string url = Str(a, "browser_download_url"), digest = Str(a, "digest");
            if (!url.StartsWith(AssetPrefix, StringComparison.Ordinal)) throw new Exception("내려받을 주소가 예상과 달라요");
            if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71) throw new Exception("파일을 검사할 해시가 없어요");
            return new UpdateInfo { Ver = v, Url = url, Sha256 = digest.Substring(7), Size = Convert.ToInt64(a["size"]) };
        }
        throw new Exception("릴리스에 " + AssetName + "가 없어요");
    }
    static string Str(Dictionary<string, object> d, string k) {
        object o;
        return d.TryGetValue(k, out o) && o != null ? o.ToString() : "";
    }

    // exe 옆에 .new로 내려받고 크기, SHA-256, 제품 이름, 버전을 모두 확인해요. 하나라도 다르면 지우고 예외를 던져요.
    public static void Download(UpdateInfo u, string exe) {
        if (u.Size <= 0 || u.Size > MaxSize) throw new Exception("파일 크기가 이상해요");
        string tmp = NewPath(exe);
        try {
            using (HttpWebResponse r = Get(u.Url))
            using (Stream src = r.GetResponseStream())
            using (FileStream dst = File.Create(tmp)) {
                byte[] buf = new byte[65536];
                long total = 0;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) {
                    total += n;
                    if (total > u.Size) throw new Exception("파일 크기가 달라요");
                    dst.Write(buf, 0, n);
                }
                if (total != u.Size) throw new Exception("파일을 끝까지 받지 못했어요");
            }
            string hash;
            using (SHA256 sha = SHA256.Create())
            using (FileStream f = File.OpenRead(tmp)) hash = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
            if (!hash.Equals(u.Sha256, StringComparison.OrdinalIgnoreCase)) throw new Exception("파일 해시가 달라요");
            FileVersionInfo vi = FileVersionInfo.GetVersionInfo(tmp);
            if (vi.ProductName != Product || new Version(vi.FileMajorPart, vi.FileMinorPart, vi.FileBuildPart) != u.Ver) throw new Exception("파일의 버전 정보가 달라요");
        } catch {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    // 실행 중인 exe는 지울 수 없지만 이름은 바꿀 수 있어요. 지금 exe를 .old로 옮기고 .new를 그 자리에 놓아요.
    public static void Swap(string exe) {
        File.Delete(OldPath(exe));
        File.Move(exe, OldPath(exe));
        try { File.Move(NewPath(exe), exe); }
        catch { File.Move(OldPath(exe), exe); throw; }
    }

    // 새 exe를 켜고 잠깐 지켜봐요. 켜지지 않거나 바로 오류로 끝나면 예전 exe로 되돌리고 false를 돌려줘요.
    public static bool StartNew(string exe, string args) {
        string why;
        try {
            using (Process p = Start(exe, args)) {
                if (!p.WaitForExit(6000) || p.ExitCode == 0) return true;
                why = "종료 코드 " + p.ExitCode;
            }
        } catch (Exception e) { why = e.Message; }
        Log.W("업데이트한 프로그램이 켜지지 않아 되돌림: " + why);
        File.Delete(exe);
        File.Move(OldPath(exe), exe);
        return false;
    }
    public static Process Start(string exe, string args) {
        return Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
    }

    public static void CleanUp(string exe) {
        foreach (string f in new string[] { OldPath(exe), NewPath(exe) }) {
            try { File.Delete(f); } catch { }   // 예전 exe가 아직 끝나는 중이면 다음에 지워요
        }
    }
}

// ---------------------------------------------------------------- 작업 스레드: 장치 연결 유지, HDMI 감시, LED 자동 꺼짐, 요청 처리
class Worker {
    readonly object qlock = new object();
    readonly Queue<Action> jobs = new Queue<Action>();
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    readonly ManualResetEvent pausedAck = new ManualResetEvent(false);
    volatile bool stopping, paused;
    Thread thread;
    readonly Action<Action> ui;

    public volatile bool Connected;
    public Action<bool, string> ConnectionChanged;   // UI 스레드에서 호출
    public Action<int, int> SignalChanged;           // cable, stable
    public Action<bool, DateTime> LedChanged;        // 켜짐 여부, 꺼질 시각(없으면 MaxValue)

    readonly object setLock = new object();
    LedConfig led = new LedConfig();
    public const int PreviewSeconds = 10;   // 설정을 바꿨을 때 미리 보여 주는 최대 시간

    public bool QuietStart;   // 업데이트 뒤 다시 켜졌을 때: 첫 연결에서 LED를 켜지 않아요
    bool ledOn;
    DateTime offAt = DateTime.MaxValue;
    DateTime nextLedCheck = DateTime.MinValue;
    int lastState = -1, pending = -1, pendingCount, errors, lastCable = -2, lastStable = -2;
    string lastErr;

    public Worker(Action<Action> ui) { this.ui = ui; }

    public void Start(int delayMs) {
        thread = new Thread(delegate () {
            if (delayMs > 0) Thread.Sleep(delayMs);
            Loop();
        });
        thread.IsBackground = true;
        thread.Name = "device";
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public void Stop() {
        stopping = true;
        wake.Set();
        if (thread != null) thread.Join(8000);
    }

    public void Post(Action a) {
        lock (qlock) jobs.Enqueue(a);
        wake.Set();
    }

    // 제조사 프로그램을 쓰는 동안 장치를 놓아 줘요.
    public bool Pause(int timeoutMs) {
        pausedAck.Reset();
        paused = true;
        wake.Set();
        return pausedAck.WaitOne(timeoutMs);
    }
    public void Resume() { paused = false; wake.Set(); }

    public const int StoreOnly = -2, ApplyCurrent = -1;
    // previewState: 바꾼 설정이 어느 상태 것인지(0 신호 없음, 1 신호 있음).
    //   지금 HDMI 상태와 같을 때만 그 모양을 잠깐 보여 줘요. 장치가 같은 모양도 상태에 따라 다르게
    //   보여 주기 때문에, 다른 상태의 모양을 지금 켜면 실제와 다르게 보여요.
    //   ApplyCurrent: 지금 HDMI 상태에 맞게 다시 적용 / StoreOnly: 저장만
    public void SetLed(LedConfig c, int previewState) {
        lock (setLock) led = c;
        if (previewState == StoreOnly) return;
        Post(delegate () {
            LedConfig cur = GetLed();
            int st = CurState();
            if (!cur.Auto) LedApply(true, st);
            else if (previewState < 0) ShowLed(st, cur.Sec[st]);
            else if (previewState == st) ShowLed(st, Math.Min(PreviewSeconds, cur.Sec[st]));
        });
    }
    LedConfig GetLed() {
        lock (setLock) return led;
    }
    int CurState() {
        if (lastState >= 0) return lastState;
        return lastStable == 1 ? LedConfig.Signal : LedConfig.NoSignal;
    }
    public void ShowLedNow() {
        Post(delegate () {
            LedConfig c = GetLed();
            int st = CurState();
            if (c.Auto) ShowLed(st, c.Sec[st]); else LedApply(true, st);
        });
    }

    void UI(Action a) { try { ui(a); } catch { } }

    void Loop() {
        DateTime nextPoll = DateTime.MinValue, nextTry = DateTime.MinValue;
        while (!stopping) {
            try {
                if (paused) {
                    if (Connected) Disconnect("제조사 프로그램을 쓰는 중이에요. 닫으면 다시 연결해요.", true);
                    DrainJobs(false);
                    pausedAck.Set();
                    wake.WaitOne(500);
                    continue;
                }
                if (!Connected && DateTime.Now >= nextTry) {
                    string err;
                    if (Dev.Open(1500, out err)) {
                        Connected = true;
                        errors = 0; lastState = -1; pending = -1; ledOn = false; offAt = DateTime.MaxValue;
                        lastCable = lastStable = -2; lastErr = null;
                        Log.W("연결됨 (LED MCU " + (Dev.LedOk ? "OK" : "없음") + ")");
                        UI(delegate () { if (ConnectionChanged != null) ConnectionChanged(true, null); });
                        nextPoll = DateTime.Now;
                    } else {
                        Dev.Close();
                        nextTry = DateTime.Now.AddSeconds(3);
                        if (err != lastErr) {
                            lastErr = err;
                            Log.W("연결 실패: " + err);
                            string msg = err;
                            UI(delegate () { if (ConnectionChanged != null) ConnectionChanged(false, msg); });
                        }
                    }
                }
                DrainJobs(Connected);
                if (Connected && DateTime.Now >= nextPoll) {
                    Poll();
                    nextPoll = DateTime.Now.AddSeconds(1);
                }
                int wait = 500;
                if (Connected) wait = Math.Max(20, Math.Min(1000, (int)(nextPoll - DateTime.Now).TotalMilliseconds));
                wake.WaitOne(wait);
            } catch (Exception e) {
                Log.W("작업 오류: " + e);
                Thread.Sleep(1000);
            }
        }
        try {
            if (Connected) {
                if (GetLed().Auto && ledOn) LedApply(false, 0);
                Dev.Close();
                Connected = false;
            }
        } catch { }
        Log.W("작업 스레드 종료");
    }

    void DrainJobs(bool run) {
        while (true) {
            Action a;
            lock (qlock) { if (jobs.Count == 0) return; a = jobs.Dequeue(); }
            if (!run) continue;
            try { a(); } catch (Exception e) { Log.W("요청 처리 오류: " + e); }
        }
    }

    void Disconnect(string msg, bool ledOff) {
        try {
            if (ledOff && GetLed().Auto && ledOn) LedApply(false, 0);
        } catch { }
        Dev.Close();
        Connected = false;
        ledOn = false; offAt = DateTime.MaxValue; lastState = -1;
        lastErr = null;
        Log.W("연결 해제: " + msg);
        UI(delegate () {
            if (ConnectionChanged != null) ConnectionChanged(false, msg);
            if (LedChanged != null) LedChanged(false, DateTime.MaxValue);
        });
    }

    void Poll() {
        int cable;
        int st = Dev.Signal(out cable);
        if (st < 0) {
            if (++errors >= 3) Disconnect("장치와 연결이 끊어졌어요. 다시 찾는 중이에요.", false);
            return;
        }
        errors = 0;
        if (cable != lastCable || st != lastStable) {
            lastCable = cable; lastStable = st;
            int c = cable, s = st;
            UI(delegate () { if (SignalChanged != null) SignalChanged(c, s); });
        }
        bool changed = false;
        if (lastState < 0) {
            lastState = st;                 // 연결 직후 한 번 현재 상태를 보여 줌
            changed = true;
        } else if (st != lastState) {
            if (st == pending) pendingCount++; else { pending = st; pendingCount = 1; }
            if (pendingCount >= 2) {        // 2초보다 짧은 깜빡임은 무시
                lastState = st; pending = -1;
                changed = true;
            }
        } else {
            pending = -1;
        }
        LedConfig cfg = GetLed();
        if (changed) {
            Log.W("HDMI " + (st == 1 ? "신호 있음" : "신호 없음") + " (cable=" + cable + ")");
            // 자동 꺼짐: 그 상태의 모양으로 정해 둔 시간만큼 켬 / 자동 꺼짐 끔: 그 상태의 모양을 계속 켜 둠
            if (cfg.Auto && QuietStart) LedApply(false, st);
            else if (cfg.Auto) ShowLed(st, cfg.Sec[st]);
            else LedApply(true, st);
            QuietStart = false;
        }
        if (cfg.Auto && ledOn && DateTime.Now >= offAt) {
            if (LedApply(false, st)) offAt = DateTime.MaxValue;
        }
        // 장치가 초기화되면 0x01이 1로 돌아와 LED가 다시 켜져요. 꺼 둔 동안 가끔 확인해서 다시 꺼요.
        if (cfg.Auto && !ledOn && Dev.LedOk && DateTime.Now >= nextLedCheck) {
            nextLedCheck = DateTime.Now.AddSeconds(10);
            if (Dev.LedRead(1) == 1) {
                Log.W("장치가 LED를 다시 켜서 끔");
                if (!LedApply(false, st)) nextLedCheck = DateTime.Now.AddMinutes(10);
            }
        }
    }

    // state 상태의 모양으로 켜고 seconds초 뒤에 꺼지게 해요.
    void ShowLed(int state, int seconds) {
        if (LedApply(true, state)) {
            offAt = ledOn ? DateTime.Now.AddSeconds(seconds) : DateTime.MaxValue;
            bool lit = ledOn;
            DateTime t = offAt;
            UI(delegate () { if (LedChanged != null) LedChanged(lit, t); });
        }
    }

    // 켜기: 모양(0x03, 0x04)을 쓰고 0x01을 켜요. 신호가 없으면 장치가 모양 대신 하얗게 깜빡여요.
    //   신호 없을 때 깜빡임을 꺼 두었거나 신호 있을 때 두 모양이 모두 꺼짐이면 0x01을 꺼요.
    // 끄기: 0x01부터 끄고 모양도 0으로 돌려요. 0x01이 0이면 장치는 어떤 모양도 보여 주지 않아요.
    bool LedApply(bool on, int state) {
        if (!Dev.LedOk) return false;
        LedConfig c = GetLed();
        bool sig = state == LedConfig.Signal;
        int a = on ? c.Hdmi : 0, b = on ? c.Run : 0;
        int en = !on ? 0 : sig ? (a != 0 || b != 0 ? 1 : 0) : (c.NoSignalBlink ? 1 : 0);
        bool ok;
        if (en == 1) ok = Dev.LedSet(3, a) & Dev.LedSet(4, b) & Dev.LedSet(1, 1);
        else ok = Dev.LedSet(1, 0) & Dev.LedSet(3, a) & Dev.LedSet(4, b);
        string what = !on ? "" : sig ? " (HDMI IN=" + a + ", RUN=" + b + ")" : " (신호 없음: 하얀 깜빡임 " + (en == 1 ? "켬" : "끔") + ")";
        Log.W("LED " + (on ? "켜기" : "끄기") + what + (ok ? "" : " 실패"));
        if (ok) {
            ledOn = en == 1;
            if (!on || !c.Auto) offAt = DateTime.MaxValue;
            bool lit = ledOn;
            DateTime t = offAt;
            UI(delegate () { if (LedChanged != null) LedChanged(lit, t); });
        }
        return ok;
    }
}

// ---------------------------------------------------------------- 화면
class MainForm : Form {
    readonly string dir;
    readonly Settings cfg;
    readonly Worker worker;
    bool startHidden, exiting, suppress;
    readonly float scale;

    Label status;
    TabControl tabs;
    TabPage tabInfo, tabAudio, tabLed, tabDevice, tabApp;
    Label[] infoVals;
    CheckBox chkAutoRefresh;
    TrackBar[] sliders = new TrackBar[4];
    Label[] sliderVals = new Label[4];
    Label audioMsg;
    int[] audioPending = { -1, -1, -1, -1 };
    System.Windows.Forms.Timer audioTimer, refreshTimer, ledTimer;
    ComboBox cbEdid;
    ComboBox cbHdmi, cbRun, cbNoSignal;
    NumericUpDown[] numSec = new NumericUpDown[2];   // 0 = 신호 없을 때, 1 = 신호 있을 때
    CheckBox chkLedAuto, chkTray, chkAutostart, chkUpdate;
    Label lblUpdate;
    Button btnUpdate;
    Label ledState, lblName, lblSerial, lblFw, lblUsb, lblHdcp, lblEdidCur, edidMsg;
    Button btnHdcp, btnEdid;
    bool ledLit;
    DateTime ledOffAt = DateTime.MaxValue;
    int hdcpMode = -1, edidCur = -1;
    bool videoPending;
    System.Windows.Forms.Timer updateTimer;
    DateTime nextUpdateCheck = DateTime.Now.AddSeconds(20);
    bool updateBusy;
    volatile bool vendorOpen;
    UpdateInfo readyUpdate;          // 내려받아 검사까지 끝나 설치만 남은 버전
    public UpdateInfo Installed;     // 창이 닫힌 뒤 새 exe를 켜야 하면 그 버전
    public bool ReopenWindow;
    NotifyIcon tray;
    Icon appIcon;

    static readonly string[] HdmiModes = { "꺼짐", "초록 숨쉬기", "파랑 숨쉬기 (공장 기본)" };
    static readonly string[] RunModes = { "꺼짐", "흐르는 불빛", "무지개 (공장 기본)", "파랑 숨쉬기", "초록 숨쉬기", "파랑 깜빡임", "초록 깜빡임" };
    static readonly string[] NoSignalModes = { "꺼짐", "하얀 깜빡임 (공장 기본)" };
    static readonly string[] AudioNames = { "마이크", "라인 입력", "라인 출력", "HDMI 소리" };
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "EZCAP401P_Helper";

    public MainForm(string dir, Settings cfg, bool startHidden) {
        this.dir = dir;
        this.cfg = cfg;
        this.startHidden = startHidden;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;

        Text = "EZCAP 401P 도우미";
        Font = new Font("Malgun Gothic", 9f);
        appIcon = MakeIcon(32);
        Icon = appIcon;
        ClientSize = new Size(S(520), S(660));
        MinimumSize = new Size(S(460), S(480));
        StartPosition = FormStartPosition.Manual;   // 창 핸들을 먼저 만들기 때문에 가운데 위치는 직접 계산
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2), wa.Top + Math.Max(0, (wa.Height - Height) / 2));

        worker = new Worker(delegate (Action a) {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(a);
        });
        worker.ConnectionChanged = OnConnection;
        worker.SignalChanged = OnSignal;
        worker.LedChanged = OnLedChanged;
        worker.SetLed(cfg.Led(), Worker.StoreOnly);

        BuildUi();
        BuildTray();

        audioTimer = new System.Windows.Forms.Timer { Interval = 250 };
        audioTimer.Tick += delegate { FlushAudio(); };
        refreshTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        refreshTimer.Tick += delegate {
            if (Visible && WindowState != FormWindowState.Minimized && tabs.SelectedTab == tabInfo && chkAutoRefresh.Checked) RequestVideo();
        };
        refreshTimer.Start();
        ledTimer = new System.Windows.Forms.Timer { Interval = 500 };
        ledTimer.Tick += delegate { UpdateLedLabel(); };
        ledTimer.Start();
        updateTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        updateTimer.Tick += delegate { AutoUpdateTick(); };
        updateTimer.Start();
    }

    int S(int v) { return (int)Math.Round(v * scale); }

    public void StartWorker(int delayMs, bool quietLed) { worker.QuietStart = quietLed; worker.Start(delayMs); }

    protected override void SetVisibleCore(bool value) {
        if (startHidden) {
            startHidden = false;
            if (!IsHandleCreated) CreateHandle();
            value = false;
        }
        base.SetVisibleCore(value);
    }

    // ---------------- UI 구성
    Label L(string text) {
        return new Label { Text = text, AutoSize = true, Margin = new Padding(S(3), S(6), S(12), S(6)) };
    }
    Label LeftL(string text) {
        Label l = L(text); l.Anchor = AnchorStyles.Left; return l;
    }
    NumericUpDown SecBox(int value) {
        return new NumericUpDown { Minimum = 1, Maximum = Settings.MaxLedSeconds, Value = value, Width = S(80) };
    }
    Label Header(string text) {
        return new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(S(0), S(12), S(0), S(4)) };
    }
    Label Note(string text) {
        return new Label { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(S(3), S(4), S(3), S(4)), MaximumSize = new Size(S(470), 0) };
    }
    TableLayoutPanel Grid(int cols) {
        TableLayoutPanel t = new TableLayoutPanel { ColumnCount = cols, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
        for (int i = 0; i < cols - 1; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return t;
    }
    // 스크롤은 바깥 Panel이 맡고, 안쪽 표는 내용 높이만큼만 커져요.
    // (표 자체에 AutoScroll을 켜면 마지막 줄이 늘어난 높이 때문에 필요 없는 스크롤바가 남을 수 있어요)
    TableLayoutPanel Page(TabPage tp) {
        Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        TableLayoutPanel t = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(S(10), S(4), S(10), S(10)) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scroll.Controls.Add(t);
        tp.Controls.Add(scroll);
        return t;
    }
    void Add(TableLayoutPanel page, Control c) {
        c.Dock = c is Label ? DockStyle.None : DockStyle.Top;
        page.Controls.Add(c);
    }
    FlowLayoutPanel Row(params Control[] cs) {
        FlowLayoutPanel f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0), FlowDirection = FlowDirection.LeftToRight };
        foreach (Control c in cs) f.Controls.Add(c);
        return f;
    }
    Button Btn(string text, EventHandler click) {
        Button b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(S(6), S(2), S(6), S(2)), Margin = new Padding(S(3), S(6), S(6), S(6)) };
        b.Click += click;
        return b;
    }

    void BuildUi() {
        SuspendLayout();
        tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(S(12), S(4)) };
        tabInfo = new TabPage("영상 정보");
        tabAudio = new TabPage("오디오");
        tabLed = new TabPage("LED");
        tabDevice = new TabPage("장치 · EDID");
        tabApp = new TabPage("프로그램");
        tabs.TabPages.AddRange(new TabPage[] { tabInfo, tabAudio, tabLed, tabDevice, tabApp });
        tabs.SelectedIndexChanged += delegate { OnTabChanged(); };

        // 영상 정보
        TableLayoutPanel p = Page(tabInfo);
        Add(p, Header("입력 영상"));
        string[] names = { "입력 단자", "HDMI 케이블", "영상 신호", "해상도", "주사율", "색 형식", "색 깊이", "스캔 방식", "HDR", "입력 HDCP", "오디오" };
        TableLayoutPanel g = Grid(2);
        infoVals = new Label[names.Length];
        for (int i = 0; i < names.Length; i++) {
            g.Controls.Add(L(names[i]), 0, i);
            infoVals[i] = L("-");
            g.Controls.Add(infoVals[i], 1, i);
        }
        Add(p, g);
        chkAutoRefresh = new CheckBox { Text = "2초마다 자동으로 새로고침", AutoSize = true, Checked = cfg.AutoRefresh, Margin = new Padding(S(12), S(10), S(3), S(3)) };
        chkAutoRefresh.CheckedChanged += delegate { cfg.AutoRefresh = chkAutoRefresh.Checked; cfg.Save(); };
        Add(p, Row(Btn("새로고침", delegate { RequestVideo(); }), chkAutoRefresh));

        // 오디오
        p = Page(tabAudio);
        Add(p, Header("음량"));
        g = Grid(3);
        g.ColumnStyles.Clear();
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(70)));
        for (int i = 0; i < 4; i++) {
            int ch = i;
            Label name = L(AudioNames[i]);
            name.Anchor = AnchorStyles.Left;
            g.Controls.Add(name, 0, i);
            TrackBar tb = new TrackBar { Minimum = 0, Maximum = Dev.AudioMax[i], TickStyle = TickStyle.None, AutoSize = false, Height = S(32), Dock = DockStyle.Fill, Enabled = false, LargeChange = 4, SmallChange = 1 };
            tb.ValueChanged += delegate { OnSlider(ch); };
            sliders[i] = tb;
            g.Controls.Add(tb, 1, i);
            sliderVals[i] = L("-");
            sliderVals[i].Anchor = AnchorStyles.Left;
            g.Controls.Add(sliderVals[i], 2, i);
        }
        Add(p, g);
        Add(p, Note("맨 왼쪽(0)으로 내리면 그 소리가 꺼져요. 바꾼 값은 바로 장치에 적용돼요."));
        audioMsg = Note("");
        Add(p, Row(Btn("장치에서 다시 읽기", delegate { RequestAudio(); }), audioMsg));

        // LED (신호 있을 때를 먼저 보여 줘요)
        p = Page(tabLed);
        // 두 묶음의 입력 상자가 같은 줄에 오도록 표 하나에 제목 줄까지 넣어요.
        g = Grid(2);
        Label h1 = Header("HDMI 신호가 있을 때"), h2 = Header("HDMI 신호가 없을 때");
        cbHdmi = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(200) };
        cbHdmi.Items.AddRange(HdmiModes);
        cbHdmi.SelectedIndex = cfg.LedHdmi;
        cbRun = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(200) };
        cbRun.Items.AddRange(RunModes);
        cbRun.SelectedIndex = cfg.LedRun;
        cbNoSignal = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(200) };
        cbNoSignal.Items.AddRange(NoSignalModes);
        cbNoSignal.SelectedIndex = cfg.LedNoSignalBlink ? 1 : 0;
        numSec[LedConfig.Signal] = SecBox(cfg.LedSec[LedConfig.Signal]);
        numSec[LedConfig.NoSignal] = SecBox(cfg.LedSec[LedConfig.NoSignal]);
        g.Controls.Add(h1, 0, 0); g.SetColumnSpan(h1, 2);
        g.Controls.Add(LeftL("HDMI IN 표시등"), 0, 1); g.Controls.Add(cbHdmi, 1, 1);
        g.Controls.Add(LeftL("RUN 표시등"), 0, 2); g.Controls.Add(cbRun, 1, 2);
        g.Controls.Add(LeftL("켜 두는 시간"), 0, 3); g.Controls.Add(Row(numSec[LedConfig.Signal], LeftL("초")), 1, 3);
        g.Controls.Add(h2, 0, 4); g.SetColumnSpan(h2, 2);
        g.Controls.Add(LeftL("대기 표시"), 0, 5); g.Controls.Add(cbNoSignal, 1, 5);
        g.Controls.Add(LeftL("켜 두는 시간"), 0, 6); g.Controls.Add(Row(numSec[LedConfig.NoSignal], LeftL("초")), 1, 6);
        Add(p, g);
        cbHdmi.SelectedIndexChanged += delegate { OnLedSettings(LedConfig.Signal); };
        cbRun.SelectedIndexChanged += delegate { OnLedSettings(LedConfig.Signal); };
        numSec[LedConfig.Signal].ValueChanged += delegate { OnLedSettings(LedConfig.Signal); };
        cbNoSignal.SelectedIndexChanged += delegate { OnLedSettings(LedConfig.NoSignal); };
        numSec[LedConfig.NoSignal].ValueChanged += delegate { OnLedSettings(LedConfig.NoSignal); };
        Add(p, Header("자동 꺼짐"));
        chkLedAuto = new CheckBox { Text = "HDMI 상태가 바뀔 때만 켜고, 켜 두는 시간이 지나면 끄기", AutoSize = true, Checked = cfg.LedAuto, Margin = new Padding(S(3), S(4), S(3), S(4)) };
        Add(p, chkLedAuto);
        ledState = L("현재 LED: -");
        Add(p, Row(Btn("지금 켜 보기", delegate { worker.ShowLedNow(); }), ledState));
        Add(p, Note("자동 꺼짐을 켜 두면 HDMI 신호가 생기거나 끊길 때마다 그 상태의 모양으로 켜 두는 시간만큼 켜졌다가 꺼져요. 끄면 지금 상태에 맞는 모양이 계속 켜져 있어요.\n" +
            "신호가 있을 때는 평소에 HDMI IN 모양이 보이고, OBS 같은 프로그램이 영상을 받는 동안에는 RUN 모양이 보여요.\n" +
            "신호가 없을 때는 장치가 모양 설정과 상관없이 하얗게 깜빡여요. 그래서 깜빡임을 켤지 끌지만 고를 수 있어요.\n" +
            "케이블이 꽂혀 있어도 기기가 꺼져 있거나 화면을 보내지 않으면 '신호 없음'이에요.\n" +
            "지금 HDMI 상태 쪽 설정을 바꾸면 잠깐(최대 " + Worker.PreviewSeconds + "초) 켜서 보여 줘요.\n" +
            "LED 자동 제어는 이 프로그램이 실행 중일 때만 동작해요. PC를 껐다 켜면 장치가 LED를 다시 켜니, '프로그램' 탭에서 Windows 자동 실행을 켜 두세요."));
        chkLedAuto.CheckedChanged += delegate { OnLedSettings(Worker.ApplyCurrent); };
        UpdateLedEnabled();

        // 장치 · EDID
        p = Page(tabDevice);
        Add(p, Header("장치 정보"));
        g = Grid(2);
        lblName = L("-"); lblSerial = L("-"); lblFw = L("-"); lblUsb = L("-");
        g.Controls.Add(L("장치 이름"), 0, 0); g.Controls.Add(lblName, 1, 0);
        g.Controls.Add(L("시리얼 번호"), 0, 1); g.Controls.Add(lblSerial, 1, 1);
        g.Controls.Add(L("펌웨어 버전"), 0, 2); g.Controls.Add(lblFw, 1, 2);
        g.Controls.Add(L("USB ID"), 0, 3); g.Controls.Add(lblUsb, 1, 3);
        Add(p, g);

        Add(p, Header("HDCP"));
        lblHdcp = L("HDCP: -");
        lblHdcp.Anchor = AnchorStyles.Left;
        btnHdcp = Btn("HDCP 켜기", delegate { ToggleHdcp(); });
        btnHdcp.Enabled = false;
        Add(p, Row(lblHdcp, btnHdcp));
        Add(p, Note("제조사 프로그램의 ENABLE HDCP / DISABLE HDCP 버튼과 같은 설정이에요."));

        Add(p, Header("EDID (입력 기기에 알려 줄 해상도·주사율)"));
        lblEdidCur = L("현재: -");
        Add(p, lblEdidCur);
        cbEdid = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(330) };
        btnEdid = Btn("적용", delegate { ApplyEdid(); });
        btnEdid.Enabled = false;
        Add(p, Row(cbEdid, btnEdid));
        edidMsg = Note("EDID를 바꾸기 전에 OBS 같은 캡처 프로그램을 먼저 닫아 주세요.");
        Add(p, edidMsg);

        Add(p, Header("펌웨어 업데이트"));
        Add(p, Row(Btn("제조사 프로그램 열기 (UVC Multi-Tool)", delegate { OpenVendorTool(); })));
        Add(p, Note("펌웨어 업데이트는 제조사 프로그램으로 해요. 여는 동안 이 프로그램은 장치를 잠시 놓아요."));

        // 프로그램
        p = Page(tabApp);
        Add(p, Header("실행"));
        chkTray = new CheckBox { Text = "창을 닫으면 트레이로 숨기기", AutoSize = true, Checked = cfg.CloseToTray, Margin = new Padding(S(3), S(4), S(3), S(2)) };
        chkTray.CheckedChanged += delegate { cfg.CloseToTray = chkTray.Checked; cfg.Save(); };
        chkAutostart = new CheckBox { Text = "Windows를 켤 때 트레이로 자동 실행", AutoSize = true, Checked = AutostartEnabled(), Margin = new Padding(S(3), S(2), S(3), S(4)) };
        chkAutostart.CheckedChanged += delegate { SetAutostart(chkAutostart.Checked); };
        chkUpdate = new CheckBox { Text = "새 버전이 나오면 자동으로 업데이트", AutoSize = true, Checked = cfg.AutoUpdate, Margin = new Padding(S(3), S(2), S(3), S(4)) };
        chkUpdate.CheckedChanged += delegate { cfg.AutoUpdate = chkUpdate.Checked; cfg.Save(); nextUpdateCheck = DateTime.Now; };
        btnUpdate = Btn("지금 업데이트 확인", delegate { CheckUpdate(true); });
        lblUpdate = LeftL("현재 버전 v" + Updater.Current);
        Add(p, chkTray);
        Add(p, chkAutostart);
        Add(p, Note("PC를 껐다 켜면 장치가 LED를 다시 켜요. 자동 실행을 켜 두면 이 프로그램이 정해 둔 시간 뒤에 꺼 줘요."));
        Add(p, Header("업데이트"));
        Add(p, chkUpdate);
        Add(p, Row(btnUpdate, lblUpdate));
        Add(p, Note("GitHub 릴리스에서 새 버전을 받아요. 창이 닫혀 있고 LED가 꺼져 있을 때 설치하고, 설정은 그대로 남아요."));

        status = new Label { Dock = DockStyle.Top, AutoSize = false, Height = S(30), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(10), 0, S(10), 0), Text = "장치를 찾는 중…" };
        Controls.Add(tabs);
        Controls.Add(status);
        SetStatus(false, "장치를 찾는 중…");
        ResumeLayout(true);
    }

    void BuildTray() {
        ContextMenuStrip m = new ContextMenuStrip();
        m.Items.Add("열기", null, delegate { ShowFromTray(); });
        m.Items.Add("LED 지금 켜 보기", null, delegate { worker.ShowLedNow(); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("종료", null, delegate { ExitApp(); });
        tray = new NotifyIcon { Icon = MakeIcon(16), Text = "EZCAP 401P 도우미", ContextMenuStrip = m, Visible = true };
        tray.DoubleClick += delegate { ShowFromTray(); };
    }

    static Icon MakeIcon(int size) {
        Bitmap bmp = new Bitmap(size, size);
        using (Graphics g = Graphics.FromImage(bmp)) {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using (SolidBrush br = new SolidBrush(Color.FromArgb(0, 120, 215))) g.FillEllipse(br, 0, 0, size - 1, size - 1);
            using (Font f = new Font("Segoe UI", size * 0.62f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("E", f, Brushes.White, new RectangleF(0, 0, size, size + size * 0.06f), sf);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    public void ShowFromTray() {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        OnTabChanged();
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
        if (!exiting && e.CloseReason == CloseReason.UserClosing && cfg.CloseToTray) {
            e.Cancel = true;
            Hide();
            if (!cfg.TrayTipShown) {
                tray.ShowBalloonTip(4000, "EZCAP 401P 도우미", "트레이에서 계속 실행 중이에요. 끄려면 트레이 아이콘을 오른쪽 클릭해서 '종료'를 누르세요.", ToolTipIcon.Info);
                cfg.TrayTipShown = true;
                cfg.Save();
            }
            return;
        }
        exiting = true;
        Cursor = Cursors.WaitCursor;
        worker.Stop();
        tray.Visible = false;
        base.OnFormClosing(e);
    }

    public void ExitApp() {
        exiting = true;
        Close();
    }

    // ---------------- 연결 / 상태
    void SetStatus(bool ok, string text) {
        status.Text = (ok ? "● " : "○ ") + text;
        status.ForeColor = ok ? Color.FromArgb(0, 128, 0) : Color.FromArgb(180, 90, 0);
        if (tray != null) tray.Text = Trim63("EZCAP 401P 도우미 - " + text);
    }
    static string Trim63(string s) { return s.Length > 63 ? s.Substring(0, 63) : s; }

    void OnConnection(bool ok, string msg) {
        if (ok) {
            SetStatus(true, "연결됨");
            foreach (TrackBar t in sliders) t.Enabled = true;
            RequestDeviceInfo();
            RequestAudio();
            RequestVideo();
        } else {
            SetStatus(false, string.IsNullOrEmpty(msg) ? "장치를 찾는 중…" : msg);
            foreach (TrackBar t in sliders) t.Enabled = false;
            btnHdcp.Enabled = false;
            btnEdid.Enabled = false;
            for (int i = 0; i < infoVals.Length; i++) infoVals[i].Text = "-";
        }
    }

    void OnSignal(int cable, int stable) {
        string s = cable == 0 ? "HDMI 연결 안 됨" : stable == 1 ? "HDMI 신호 있음" : "HDMI 신호 기다리는 중";
        SetStatus(true, "연결됨 · " + s);
        if (Visible && tabs.SelectedTab == tabInfo) RequestVideo();
    }

    void OnTabChanged() {
        if (!worker.Connected) return;
        if (tabs.SelectedTab == tabInfo) RequestVideo();
    }

    // ---------------- 영상 정보
    void RequestVideo() {
        if (!worker.Connected || videoPending) return;
        videoPending = true;
        worker.Post(delegate () {
            VideoInfo v = Dev.ReadVideo();
            BeginInvoke(new Action(delegate { videoPending = false; ShowVideo(v); }));
        });
    }

    void ShowVideo(VideoInfo v) {
        string[] spaces = { "RGB", "YUV 4:2:2", "YUV 4:4:4", "YUV 4:2:0", "YUV 4:0:0" };
        string[] depths = { "8비트", "10비트", "12비트", "16비트", "6비트" };
        bool sig = v.TimingOk && v.Cable != 0 && v.Stable == 1;
        infoVals[0].Text = v.Source == 0 ? "HDMI" : v.Source == 1 ? "DP" : "알 수 없음";
        infoVals[1].Text = v.Cable < 0 ? "알 수 없음" : v.Cable == 0 ? "연결 안 됨" : "연결됨";
        infoVals[2].Text = v.Stable < 0 ? "읽기 실패" : v.Cable == 0 ? "없음" : v.Stable == 1 ? "안정" : "불안정 / 기다리는 중";
        infoVals[3].Text = sig ? v.Width + " x " + v.Height : "-";
        infoVals[4].Text = sig ? v.Hz.ToString("0.00") + " Hz" : "-";
        infoVals[5].Text = sig ? (v.Space < spaces.Length ? spaces[v.Space] : "알 수 없음 (" + v.Space + ")") : "-";
        infoVals[6].Text = sig ? (v.Depth < depths.Length ? depths[v.Depth] : "알 수 없음 (" + v.Depth + ")") : "-";
        infoVals[7].Text = sig ? (v.Interlaced ? "인터레이스" : "프로그레시브") : "-";
        infoVals[8].Text = sig ? HdrName(v.Hdr) : "-";
        infoVals[9].Text = sig ? (v.Hdcp == 1 ? "HDCP 1.x" : v.Hdcp == 2 ? "HDCP 2.x" : v.Hdcp == 0 || v.Hdcp == 3 ? "없음" : "알 수 없음 (" + v.Hdcp + ")") : "-";
        infoVals[10].Text = AudioRateName(v.AudioRate);
    }

    static string HdrName(int c) {
        switch (c) {
            case 0: return "SDR";
            case 16: return "HDR10";
            case 17: return "HLG";
            case 32: return "HDR10+";
            case 48: return "Dolby Vision (표준)";
            case 49: return "Dolby Vision (저지연)";
            case 50: return "Dolby Vision (VSEM)";
        }
        return "알 수 없음 (" + c + ")";
    }

    static string AudioRateName(int c) {
        switch (c) {
            case -1: return "읽기 실패";
            case 0: return "소리 없음";
            case 1: return "32 kHz";
            case 4: return "44.1 kHz";
            case 7: return "48 kHz";
            case 8: return "96 kHz";
            case 9: return "192 kHz";
        }
        return "알 수 없음 (" + c + ")";
    }

    // ---------------- 오디오
    void RequestAudio() {
        if (!worker.Connected) return;
        worker.Post(delegate () {
            AudioState a = Dev.ReadAudio();
            BeginInvoke(new Action(delegate { ShowAudio(a); }));
        });
    }

    void ShowAudio(AudioState a) {
        int[] v = { a.Mic, a.LineIn, a.LineOut, a.Hdmi };
        suppress = true;
        for (int i = 0; i < 4; i++) {
            if (audioPending[i] >= 0) continue;
            if (v[i] >= 0) { sliders[i].Value = v[i]; sliders[i].Enabled = true; }
            else sliders[i].Enabled = false;
            sliderVals[i].Text = v[i] < 0 ? "읽기 실패" : VolText(i, v[i]);
        }
        suppress = false;
        audioMsg.Text = a.Mixer < 0 ? "음량을 읽지 못했어요." : "";
    }

    static string VolText(int ch, int v) {
        return v == 0 ? "꺼짐" : v + " / " + Dev.AudioMax[ch];
    }

    void OnSlider(int ch) {
        sliderVals[ch].Text = VolText(ch, sliders[ch].Value);
        if (suppress) return;
        audioPending[ch] = sliders[ch].Value;
        audioTimer.Stop();
        audioTimer.Start();
    }

    void FlushAudio() {
        audioTimer.Stop();
        for (int i = 0; i < 4; i++) {
            if (audioPending[i] < 0) continue;
            int ch = i, val = audioPending[i];
            audioPending[i] = -1;
            worker.Post(delegate () {
                string err = Dev.SetAudio(ch, val);
                Log.W("오디오 " + AudioNames[ch] + "=" + val + (err == null ? "" : " 실패: " + err));
                BeginInvoke(new Action(delegate { audioMsg.Text = err ?? ""; }));
            });
        }
    }

    // ---------------- LED
    // changedState: 바꾼 설정이 속한 HDMI 상태, 자동 꺼짐 체크를 바꿨으면 Worker.ApplyCurrent
    void OnLedSettings(int changedState) {
        if (suppress) return;
        cfg.LedHdmi = Math.Max(0, cbHdmi.SelectedIndex);
        cfg.LedRun = Math.Max(0, cbRun.SelectedIndex);
        cfg.LedNoSignalBlink = cbNoSignal.SelectedIndex == 1;
        for (int st = 0; st < 2; st++) cfg.LedSec[st] = (int)numSec[st].Value;
        cfg.LedAuto = chkLedAuto.Checked;
        cfg.Save();
        UpdateLedEnabled();
        worker.SetLed(cfg.Led(), changedState);
    }

    void UpdateLedEnabled() {
        // 켜 둘 것이 없으면 시간도 고를 필요가 없어요.
        numSec[LedConfig.Signal].Enabled = chkLedAuto.Checked && (cbHdmi.SelectedIndex > 0 || cbRun.SelectedIndex > 0);
        numSec[LedConfig.NoSignal].Enabled = chkLedAuto.Checked && cbNoSignal.SelectedIndex == 1;
    }

    void OnLedChanged(bool lit, DateTime offAt) {
        ledLit = lit;
        ledOffAt = offAt;
        UpdateLedLabel();
    }

    void UpdateLedLabel() {
        if (ledState == null) return;
        string s;
        if (!worker.Connected) s = "현재 LED: -";
        else if (!ledLit) s = "현재 LED: 꺼짐";
        else if (ledOffAt == DateTime.MaxValue) s = "현재 LED: 켜짐";
        else {
            int left = (int)Math.Ceiling((ledOffAt - DateTime.Now).TotalSeconds);
            s = "현재 LED: 켜짐 (" + Math.Max(0, left) + "초 뒤 꺼짐)";
        }
        if (ledState.Text != s) ledState.Text = s;
    }

    // ---------------- 장치 정보 · HDCP · EDID
    void RequestDeviceInfo() {
        worker.Post(delegate () {
            string name = Dev.Name(), serial = Dev.Serial(), fw = Dev.FwVersion();
            int hdcp = Dev.HdcpMode();
            int cur = Dev.EdidDefault();
            List<EdidEntry> list = new List<EdidEntry>();
            for (int i = 0; i < 8; i++) {
                byte[] t = Dev.EdidTable(i);
                if (!Edid.Valid(t)) continue;
                list.Add(new EdidEntry { Index = i, Table = t, Label = EdidLabel(i, t) });
            }
            BeginInvoke(new Action(delegate {
                lblName.Text = name ?? "읽기 실패";
                lblSerial.Text = serial ?? "읽기 실패";
                lblFw.Text = FwText(fw);
                lblUsb.Text = string.Format("VID {0:X4} / PID {1:X4}", Dev.VID, Dev.PID);
                ShowHdcp(hdcp);
                ShowEdid(cur, list);
            }));
        });
    }

    // "2422.02.02.01.250618.NKOV.EC401P001" → "2422.02.02.01 (빌드 250618)"
    static string FwText(string fw) {
        if (string.IsNullOrEmpty(fw)) return "읽기 실패";
        string[] p = fw.Split('.');
        if (p.Length < 5) return fw;
        return string.Join(".", p, 0, 4) + " (빌드 " + p[4] + ")";
    }

    void ShowHdcp(int mode) {
        hdcpMode = mode;
        if (mode == 0) { lblHdcp.Text = "HDCP: 꺼짐"; btnHdcp.Text = "HDCP 켜기"; btnHdcp.Enabled = true; }
        else if (mode == 1) { lblHdcp.Text = "HDCP: 켜짐"; btnHdcp.Text = "HDCP 끄기"; btnHdcp.Enabled = true; }
        else { lblHdcp.Text = mode < 0 ? "HDCP: 읽기 실패" : "HDCP: 알 수 없음 (" + mode + ")"; btnHdcp.Enabled = false; }
    }

    void ToggleHdcp() {
        if (hdcpMode != 0 && hdcpMode != 1) return;
        bool on = hdcpMode == 0;
        btnHdcp.Enabled = false;
        worker.Post(delegate () {
            bool ok = Dev.SetHdcp(on);
            Thread.Sleep(300);
            int m = Dev.HdcpMode();
            Log.W("HDCP " + (on ? "켜기" : "끄기") + ": " + (ok ? "OK" : "실패") + ", 지금 모드=" + m);
            BeginInvoke(new Action(delegate {
                ShowHdcp(m);
                if (!ok) MessageBox.Show(this, "HDCP 설정에 실패했어요.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }));
        });
    }

    // 해상도별 최고 주사율을 "1080p 144Hz"처럼 보여 줘요. 0번(기본)은 여러 개를 나열해요.
    static string EdidLabel(int idx, byte[] t) {
        List<string> order = new List<string>();
        Dictionary<string, int> best = new Dictionary<string, int>();
        foreach (string s in Edid.Timings(t)) {
            int x = s.IndexOf('x'), at = s.IndexOf('@');
            if (x < 0 || at < 0 || s.Contains("i")) continue;
            string res = ResName(s.Substring(0, at));
            int hz;
            if (!int.TryParse(s.Substring(at + 1), out hz)) continue;
            if (!best.ContainsKey(res)) { order.Add(res); best[res] = hz; }
            else if (hz > best[res]) best[res] = hz;
        }
        List<string> parts = new List<string>();
        foreach (string r in order) parts.Add(r + " " + best[r] + "Hz");
        if (idx == 0) return "기본" + (parts.Count > 0 ? " (" + string.Join(", ", parts.ToArray()) + ")" : "");
        return parts.Count > 0 ? parts[0] : "프리셋 " + idx;
    }

    static string ResName(string wxh) {
        switch (wxh) {
            case "3840x2160": return "4K";
            case "2560x1440": return "1440p";
            case "1920x1080": return "1080p";
            case "1280x720": return "720p";
        }
        return wxh;
    }

    static int EdidSortKey(EdidEntry e) {
        if (e.Index == 0) return 0;
        List<string> tm = Edid.Timings(e.Table);
        if (tm.Count == 0) return 1000000 + e.Index;
        string s = tm[0];
        int x = s.IndexOf('x'), at = s.IndexOf('@'), w, hz;
        if (x < 0 || at < 0 || !int.TryParse(s.Substring(0, x), out w) || !int.TryParse(s.Substring(at + 1), out hz)) return 1000000 + e.Index;
        return w * 1000 + hz;
    }

    void ShowEdid(int cur, List<EdidEntry> list) {
        edidCur = cur;
        list.Sort(delegate (EdidEntry a, EdidEntry b) { return EdidSortKey(a).CompareTo(EdidSortKey(b)); });
        cbEdid.Items.Clear();
        EdidEntry sel = null;
        foreach (EdidEntry e in list) { cbEdid.Items.Add(e); if (e.Index == cur) sel = e; }
        if (sel != null) cbEdid.SelectedItem = sel;
        else if (cbEdid.Items.Count > 0) cbEdid.SelectedIndex = 0;
        lblEdidCur.Text = "현재: " + (sel != null ? sel.Label : cur < 0 ? "읽기 실패" : "번호 " + cur);
        btnEdid.Enabled = cbEdid.Items.Count > 0;
    }

    void ApplyEdid() {
        EdidEntry e = cbEdid.SelectedItem as EdidEntry;
        if (e == null) return;
        if (e.Index == edidCur) { edidMsg.Text = "이미 이 EDID를 쓰고 있어요."; return; }
        if (MessageBox.Show(this, "EDID를 '" + e.Label + "'(으)로 바꿀까요?\n\n바꾸면 입력 기기가 화면을 다시 잡느라 잠깐 끊길 수 있어요.\nOBS 같은 캡처 프로그램은 먼저 닫아 주세요.",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        btnEdid.Enabled = false;
        int idx = e.Index;
        worker.Post(delegate () {
            byte[] t = Dev.EdidTable(idx);                 // 바꾸기 전에 그 표가 정상인지 다시 확인
            bool ok = Edid.Valid(t) && Dev.SetEdidDefault(idx);
            Thread.Sleep(300);
            int now = Dev.EdidDefault();
            Log.W("EDID 기본값 " + idx + ": " + (ok ? "OK" : "실패") + ", 지금=" + now);
            BeginInvoke(new Action(delegate {
                edidCur = now;
                EdidEntry sel = null;
                foreach (EdidEntry x in cbEdid.Items) if (x.Index == now) sel = x;
                lblEdidCur.Text = "현재: " + (sel != null ? sel.Label : now < 0 ? "읽기 실패" : "번호 " + now);
                btnEdid.Enabled = true;
                edidMsg.Text = ok && now == idx ? "바꿨어요. 화면이 안 나오면 HDMI 케이블을 한 번 뺐다 꽂아 주세요." : "EDID를 바꾸지 못했어요.";
            }));
        });
    }

    // ---------------- 제조사 프로그램
    string FindVendorTool() {
        if (!string.IsNullOrEmpty(cfg.VendorTool) && File.Exists(cfg.VendorTool)) return cfg.VendorTool;
        try {
            string[] found = Directory.GetFiles(Path.Combine(dir, "vendor"), "UVC Multi-Tool*.exe");
            if (found.Length > 0) return found[0];
        } catch { }
        using (OpenFileDialog d = new OpenFileDialog { Title = "제조사 프로그램(UVC Multi-Tool) 찾기", Filter = "프로그램 (*.exe)|*.exe" }) {
            if (d.ShowDialog(this) != DialogResult.OK) return null;
            cfg.VendorTool = d.FileName;
            cfg.Save();
            return d.FileName;
        }
    }

    void OpenVendorTool() {
        string path = FindVendorTool();
        if (path == null) return;
        if (MessageBox.Show(this, "제조사 프로그램을 열어요.\n\n여는 동안 이 프로그램은 장치 연결을 잠시 놓고, LED 자동 꺼짐도 멈춰요.\n제조사 프로그램을 닫으면 자동으로 다시 연결해요.",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        SetStatus(false, "제조사 프로그램을 여는 중…");
        vendorOpen = true;   // 펌웨어 업데이트 중일 수 있으니 이 동안에는 앱을 업데이트하지 않아요
        Thread t = new Thread(delegate () {
            try {
                worker.Pause(10000);
                Process pr = Process.Start(new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = true });
                Log.W("제조사 프로그램 실행: " + path);
                if (pr != null) pr.WaitForExit();
                Log.W("제조사 프로그램 종료");
            } catch (Exception e) {
                Log.W("제조사 프로그램 실행 실패: " + e.Message);
                string msg = e.Message;
                BeginInvoke(new Action(delegate { MessageBox.Show(this, "제조사 프로그램을 열지 못했어요.\n" + msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }));
            } finally {
                vendorOpen = false;
                worker.Resume();
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    // ---------------- 업데이트
    // 켜고 20초 뒤, 그다음부터 6시간마다 확인해요. 설치는 방해되지 않을 때(창이 숨어 있고 LED가 꺼져 있을 때)만 해요.
    void AutoUpdateTick() {
        if (!cfg.AutoUpdate || updateBusy || exiting) return;
        if (readyUpdate != null) {
            if (!Visible && !ledLit && !vendorOpen) InstallUpdate(false);
            return;
        }
        if (DateTime.Now >= nextUpdateCheck) CheckUpdate(false);
    }

    void CheckUpdate(bool manual) {
        if (updateBusy) return;
        if (manual && vendorOpen) { lblUpdate.Text = "제조사 프로그램을 닫은 뒤 다시 눌러 주세요."; return; }
        if (manual && readyUpdate != null) { InstallUpdate(true); return; }
        updateBusy = true;
        btnUpdate.Enabled = false;
        lblUpdate.Text = "확인하는 중…";
        string exe = Application.ExecutablePath, skip = manual ? "" : cfg.SkipVersion;
        ThreadPool.QueueUserWorkItem(delegate {
            UpdateInfo u = null;
            string err = null;
            bool skipped = false;
            try {
                u = Updater.Check();
                skipped = u != null && u.Ver.ToString() == skip;
                if (u != null && !skipped) {
                    Log.W("새 버전 v" + u.Ver + " 내려받는 중");
                    Updater.Download(u, exe);
                }
            } catch (Exception e) { err = e.Message; Log.W("업데이트 확인 실패: " + e.Message); }
            try { BeginInvoke(new Action(delegate { OnUpdateChecked(u, skipped, err, manual); })); } catch { }
        });
    }

    void OnUpdateChecked(UpdateInfo u, bool skipped, string err, bool manual) {
        updateBusy = false;
        btnUpdate.Enabled = true;
        nextUpdateCheck = err != null ? DateTime.Now.AddMinutes(30) : DateTime.Now.AddHours(6);
        if (err != null) { lblUpdate.Text = "업데이트를 확인하지 못했어요. (현재 v" + Updater.Current + ")"; return; }
        if (u == null) { lblUpdate.Text = "최신 버전이에요. (v" + Updater.Current + ")"; return; }
        if (skipped) { lblUpdate.Text = "v" + u.Ver + "은 켜지지 않아서 되돌렸어요."; return; }
        readyUpdate = u;
        lblUpdate.Text = "v" + u.Ver + " 설치 준비가 끝났어요. 창을 닫으면 설치해요.";
        if (manual) InstallUpdate(true);
    }

    // exe를 바꿔 놓고 창을 닫아요. 장치와 LED를 정리한 뒤 Main에서 새 exe를 켜요.
    void InstallUpdate(bool reopen) {
        if (vendorOpen) { lblUpdate.Text = "제조사 프로그램을 닫으면 설치할게요."; return; }
        UpdateInfo u = readyUpdate;
        readyUpdate = null;
        try { Updater.Swap(Application.ExecutablePath); } catch (Exception e) {
            Log.W("업데이트 설치 실패: " + e.Message);
            lblUpdate.Text = "설치하지 못했어요. 폴더에 쓸 수 있는지 확인해 주세요.";
            nextUpdateCheck = DateTime.Now.AddHours(6);
            return;
        }
        Log.W("v" + u.Ver + " 설치, 다시 켬");
        Installed = u;
        ReopenWindow = reopen;
        ExitApp();
    }

    public void ShowUpdatedTip() {
        lblUpdate.Text = "v" + Updater.Current + "로 업데이트했어요.";
        tray.ShowBalloonTip(4000, "EZCAP 401P 도우미", "v" + Updater.Current + "로 업데이트했어요.", ToolTipIcon.Info);
    }

    // ---------------- 자동 실행
    static bool AutostartEnabled() {
        try {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null;
        } catch { return false; }
    }

    void SetAutostart(bool on) {
        try {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey)) {
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --tray");
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
            }
            Log.W("자동 실행 " + (on ? "켬" : "끔"));
        } catch (Exception e) {
            MessageBox.Show(this, "자동 실행 설정에 실패했어요.\n" + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}

static class Program {
    [DllImport("user32")] static extern bool SetProcessDPIAware();

    static void Probe(string dir) {
        StringBuilder o = new StringBuilder();
        Action<string> w = delegate (string s) { o.AppendLine(s); };
        string err;
        if (!Dev.Open(5000, out err)) { w("연결 실패: " + err); File.WriteAllText(Path.Combine(dir, "probe.txt"), o.ToString(), Encoding.UTF8); return; }
        try {
            w("이름: " + Dev.Name());
            w("시리얼: " + Dev.Serial());
            byte[] cv = Dev.CustomerVerRaw();
            w("Customer_Ver: " + (cv == null ? "실패" : Dev.FwVersion() + Edid.Hex(cv, 0x80)));
            w("LED MCU: " + Dev.LedOk + " reg1=" + Dev.LedRead(1) + " reg3=" + Dev.LedRead(3) + " reg4=" + Dev.LedRead(4) + " reg30=" + Dev.LedRead(0x30));
            int cable;
            int st = Dev.Signal(out cable);
            w("signal=" + st + " cable=" + cable);
            byte[] b = new byte[8];
            w("source ret=" + Sdk.getSource(b) + " val=" + b[0]);
            byte[] t = new byte[64];
            w("timing ret=" + Sdk.getTiming(t) + Edid.Hex(t, 48));
            VideoInfo v = Dev.ReadVideo();
            w(string.Format("video: {0}x{1} {2:0.00}Hz il={3} depth={4} space={5} hdr={6} hdcp={7} audio={8}", v.Width, v.Height, v.Hz, v.Interlaced, v.Depth, v.Space, v.Hdr, v.Hdcp, v.AudioRate));
            byte[] mx = new byte[4]; int r = Sdk.getMixer(mx); w("mixer ret=" + r + " val=0x" + (mx[0] | mx[1] << 8).ToString("X4"));
            byte[] g = new byte[4]; r = Sdk.getAdc(g); w("adc ret=" + r + " gain=" + (short)(g[0] | g[1] << 8));
            g = new byte[4]; r = Sdk.getHdmiVol(g); w("hdmiVol ret=" + r + " gain=" + (short)(g[0] | g[1] << 8));
            g = new byte[4]; r = Sdk.getHpOut(g); w("hpOut ret=" + r + " gain=" + (short)(g[0] | g[1] << 8));
            g = new byte[4]; r = Sdk.getHpMute(g); w("hpMute ret=" + r + " val=" + g[0]);
            byte[] lw = new byte[4]; lw[0] = 0x0F; byte[] lo = new byte[8];
            r = Sdk.getMcu(0, 0x1B, 1, lw, 2, lo);
            w("lineIn ret=" + r + " bytes=" + lo[0].ToString("X2") + " " + lo[1].ToString("X2"));
            AudioState a = Dev.ReadAudio();
            w(string.Format("audio sliders: mic={0} linein={1} lineout={2} hdmi={3}", a.Mic, a.LineIn, a.LineOut, a.Hdmi));
            w("hdcpMode=" + Dev.HdcpMode());
            w("edidDefault=" + Dev.EdidDefault());
            for (int i = 0; i < 8; i++) {
                byte[] e = Dev.EdidTable(i);
                if (e == null) { w("edid[" + i + "] 읽기 실패"); continue; }
                w("edid[" + i + "] valid=" + Edid.Valid(e) + " " + Edid.Summary(e) + " timings=" + string.Join(",", Edid.Timings(e).ToArray()) + " b6f=" + e[0x6f].ToString("X2") + " bff=" + e[0xff].ToString("X2"));
                w(Edid.Hex(e, 256));
            }
        } finally {
            Dev.Close();
            File.WriteAllText(Path.Combine(dir, "probe.txt"), o.ToString(), Encoding.UTF8);
        }
    }

    const string AppTitle = "EZCAP 401P 도우미";

    // exe 옆에 SDK DLL이 없으면 제조사 툴 exe에서 꺼내요. 성공하면 null.
    static string EnsureDlls(string dir, Settings cfg, bool interactive) {
        List<string> candidates = new List<string>();
        if (!string.IsNullOrEmpty(cfg.VendorTool)) candidates.Add(cfg.VendorTool);
        foreach (string d in new string[] { Path.Combine(dir, "vendor"), dir }) {
            try { candidates.AddRange(Directory.GetFiles(d, "UVC Multi-Tool*.exe")); } catch { }
        }
        string last = null;
        foreach (string c in candidates) {
            if (!File.Exists(c)) continue;
            last = VendorDll.Extract(c, dir);
            if (last == null) { Log.W("SDK DLL을 꺼냄: " + c); return null; }
            Log.W("SDK DLL 꺼내기 실패 (" + c + "): " + last);
        }
        if (!interactive) return last ?? "제조사 프로그램(UVC Multi-Tool)을 찾지 못했어요";
        MessageBox.Show("처음 실행이라 준비가 필요해요.\n\n제조사 펌웨어 패키지에 들어 있는 'UVC Multi-Tool-….exe'를 골라 주세요.\n그 안에 든 장치 제어 DLL 두 개를 꺼내서 이 프로그램 폴더에 저장해요.",
            AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        using (OpenFileDialog d = new OpenFileDialog { Title = "제조사 프로그램(UVC Multi-Tool) 고르기", Filter = "UVC Multi-Tool (*.exe)|*.exe" }) {
            if (d.ShowDialog() != DialogResult.OK) return "제조사 프로그램을 고르지 않았어요.";
            string err = VendorDll.Extract(d.FileName, dir);
            if (err != null) return err;
            Log.W("SDK DLL을 꺼냄: " + d.FileName);
            cfg.VendorTool = d.FileName;
            cfg.Save();
            return null;
        }
    }

    [STAThread]
    static int Main(string[] args) {
        string dir = Path.GetDirectoryName(Application.ExecutablePath);
        Log.Init(dir);
        bool tray = false, probe = false, exit = false, updated = false;
        foreach (string a in args) {
            if (a == "--tray") tray = true;
            if (a == "--probe") probe = true;
            if (a == "--exit") exit = true;
            if (a == "--updated") updated = true;
        }
        if (exit) {   // 실행 중인 프로그램을 종료해요 (LED 정리 포함)
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting("Local\\ezcap401p_exit", out ev)) { ev.Set(); ev.Dispose(); }
            return 0;
        }
        if (!probe) {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }

        UpdateInfo installed = null;
        bool reopen = false;
        Settings cfg;
        bool first;
        using (Mutex mx = new Mutex(true, "Local\\ezcap401p_app", out first))
        using (EventWaitHandle showEv = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ezcap401p_show"))
        using (EventWaitHandle exitEv = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ezcap401p_exit")) {
            if (!first) {
                if (probe) { Log.W("probe: 프로그램이 실행 중이라 건너뜀"); return 4; }
                showEv.Set();
                return 0;
            }

            cfg = Settings.Load(dir);
            if (!VendorDll.Present(dir)) {
                string err = EnsureDlls(dir, cfg, !probe);
                if (err != null) {
                    Log.W(err);
                    if (!probe) MessageBox.Show(err + "\n\n프로그램을 다시 실행하면 다시 시도해요.", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 2;
                }
            }
            try { Sdk.Load(dir); } catch (Exception e) {
                Log.W(e.Message);
                if (!probe) MessageBox.Show(e.Message + "\n\nexe 옆에 RTK_IO_x86.dll과 RTICE_SDK_x86.dll이 있어야 해요.", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 2;
            }
            if (probe) {
                try { Probe(dir); } catch (Exception e) { Log.W("probe 오류: " + e); return 3; }
                return 0;
            }

            // 예전 LED 도우미(ezcap_led.exe watch)가 돌고 있으면 멈춰요. 둘이 동시에 장치를 쓰면 안 돼요.
            int delay = 0;
            EventWaitHandle old;
            if (EventWaitHandle.TryOpenExisting("Local\\ezcap_led_stop", out old)) { old.Set(); old.Dispose(); delay = 2500; Log.W("예전 ezcap_led 감시를 멈춤"); }

            Log.W("시작 v" + Application.ProductVersion + (tray ? " (트레이)" : ""));
            MainForm f = new MainForm(dir, cfg, tray);
            IntPtr h = f.Handle;   // 숨긴 채 시작해도 창 핸들은 만들어 둬요
            f.StartWorker(delay, updated);
            if (updated) f.ShowUpdatedTip(); else Updater.CleanUp(Application.ExecutablePath);
            // 업데이트로 새 프로그램을 켜는 동안 새 프로그램에 온 신호를 가로채지 않도록, 창이 닫히면 기다리기를 끝내요.
            ManualResetEvent done = new ManualResetEvent(false);
            Thread waiter = new Thread(delegate () {
                WaitHandle[] evs = { showEv, exitEv, done };
                while (true) {
                    int which;
                    try { which = WaitHandle.WaitAny(evs); } catch { return; }
                    if (which == 2) return;
                    try {
                        if (which == 0) f.BeginInvoke(new Action(f.ShowFromTray));
                        else { f.BeginInvoke(new Action(f.ExitApp)); return; }
                    } catch { return; }
                }
            });
            waiter.IsBackground = true;
            waiter.Start();
            Application.Run(f);
            done.Set();
            waiter.Join(2000);
            Log.W("종료");
            installed = f.Installed;
            reopen = f.ReopenWindow;
            GC.KeepAlive(mx);
        }
        // 뮤텍스를 놓은 뒤에 켜야 새 프로그램이 '이미 실행 중'으로 보지 않아요.
        if (installed != null) {
            string exe = Application.ExecutablePath, show = reopen ? "" : "--tray ";
            if (!Updater.StartNew(exe, show + "--updated")) {
                cfg.SkipVersion = installed.Ver.ToString();
                cfg.Save();
                Updater.Start(exe, show.Trim());
            }
        }
        return 0;
    }
}
