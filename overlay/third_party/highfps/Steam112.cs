// RA3 1.12 High FPS (60 / 120 fps) - installer and launcher for the retail 1.12 engine (Data\ra3_1.12.game).
// Copyright (C) 2026 Richard Jin. Licensed under the GNU GPL v3 or later (see LICENSE.txt).
//
// Based on "RA3 High FPS" (Steam 1.13), Copyright (C) 2026 lemiqx, GPL-3.0 (see NOTICE.txt).
// Changes by Richard Jin: port of every patch site to 1.12, in-memory launcher, on-disk installer / uninstaller
// with backup and 4 GB flag, collision-safe vehicle sway table, 60 / 120 fps menu, camera upgrade (wider zoom range,
// far plane that follows it, middle-drag pitch).
//
// Steam 1.12 and Uprising 1.0 overlay port: build-time generator only, no installer or launcher.
// The overlay handles the shared render hook, runtime selection and rollback.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Reflection;

[assembly: AssemblyTitle("RA3 1.12 High FPS (60/120 fps)")]
[assembly: AssemblyProduct("RA3 1.12 High FPS")]
[assembly: AssemblyCompany("Richard Jin")]
[assembly: AssemblyCopyright("Copyright (C) 2026 Richard Jin. GPL-3.0")]
[assembly: AssemblyVersion("1.1.1.0")]
[assembly: AssemblyFileVersion("1.1.1.0")]

class Asm {
	public readonly uint Base;
	readonly List<byte> buf = new List<byte>();
	readonly Dictionary<string, int> labels = new Dictionary<string, int>();
	readonly List<object[]> rel8 = new List<object[]>(), abs32 = new List<object[]>(), rel32 = new List<object[]>();
	public Asm(uint b) { Base = b; }
	public int Size { get { return buf.Count; } }
	public void B(params int[] bytes) { foreach (int x in bytes) buf.Add((byte)x); }
	public void Raw(byte[] b, int from, int to) { for (int i = from; i < to; i++) buf.Add(b[i]); }
	public void D32(long v) { B((int)v, (int)(v >> 8), (int)(v >> 16), (int)(v >> 24)); }
	public void F32(float f) { D32(BitConverter.ToUInt32(BitConverter.GetBytes(f), 0)); }
	public void Label(string n) { if (labels.ContainsKey(n)) throw new Exception("duplicate label " + n); labels[n] = buf.Count; }
	public void Align(int n, int pad) { while (buf.Count % n != 0) buf.Add((byte)pad); }
	public void J8(int op, string t) { B(op, 0); rel8.Add(new object[] { buf.Count - 1, t }); }
	public void A(string t) { A(t, 0); }
	public void A(string t, int add) { abs32.Add(new object[] { buf.Count, t, add }); D32(0); }
	public void CallL(string t) { B(0xE8); rel32.Add(new object[] { buf.Count, t }); D32(0); }
	public void JmpL(string t) { B(0xE9); rel32.Add(new object[] { buf.Count, t }); D32(0); }
	public void JccL(int cc, string t) { B(0x0F, cc); rel32.Add(new object[] { buf.Count, t }); D32(0); }
	public void Call(uint target) { B(0xE8); D32((long)target - (Base + buf.Count + 4)); }
	public void Jmp(uint target) { B(0xE9); D32((long)target - (Base + buf.Count + 4)); }
	public void Jcc(int cc, uint target) { B(0x0F, cc); D32((long)target - (Base + buf.Count + 4)); }
	public uint Addr(string l) { int o; if (!labels.TryGetValue(l, out o)) throw new Exception("unknown label " + l); return (uint)(Base + o); }
	public byte[] Finish() {
		byte[] o = buf.ToArray();
		foreach (var f in rel8) { int pos = (int)f[0]; int rel = labels[(string)f[1]] - (pos + 1); if (rel < -128 || rel > 127) throw new Exception("short jump out of range: " + f[1]); o[pos] = (byte)rel; }
		foreach (var f in abs32) Put32(o, (int)f[0], Addr((string)f[1]) + (uint)(int)f[2]);
		foreach (var f in rel32) { int pos = (int)f[0]; Put32(o, pos, (uint)(labels[(string)f[1]] - (pos + 4))); }
		return o;
	}
	public static void Put32(byte[] o, int p, uint v) { o[p] = (byte)v; o[p + 1] = (byte)(v >> 8); o[p + 2] = (byte)(v >> 16); o[p + 3] = (byte)(v >> 24); }
}

class Patch {
	public string What, Kind; public uint Va; public byte[] Expect, Bytes;
	public Patch(string what, string kind, uint va, byte[] expect, byte[] bytes) { What = what; Kind = kind; Va = va; Expect = expect; Bytes = bytes; }
}

delegate byte[] Reader(uint va, int n);

static class Mod {
	// Each pair is Steam retail 1.12, Uprising 1.0. Both use image base 0x400000.
#if UPRISING
	public const bool Ep1 = true;
#else
	public const bool Ep1 = false;
#endif
	static uint VA(uint retail, uint ep1) { return Ep1 ? ep1 : retail; }
	static string Sig(string retail, string ep1) { return Ep1 ? ep1 : retail; }
	public static readonly uint HalfRate = VA(0xCE0AA0, 0xCF3448);
	public static readonly uint CLIENT = VA(0xCE08F0, 0xCF3298);   // TheGameClient (+C4: client frames advancing; vt+74: frame number)
	public static readonly uint ENGINE = VA(0xCE811C, 0xCFAB1C);   // TheGameEngine: +58 sub-frame, +5C frames per tick, +60 interpolation, +6C tick start (ours)
	public static readonly uint LOGIC = VA(0xCDDE84, 0xCF0808);    // TheGameLogic: +50 frame
	public static readonly uint FFG = VA(0xCE8138, 0xCFAB38);      // global data: +50 replay fast forward
	public static readonly uint TIME = VA(0xB2AD40, 0xB36730);     // timeGetTime thunk
	public static readonly uint VALLOC = VA(0xBC70F8, 0xBD20F8);   // import: VirtualAlloc
	public static readonly uint ONE = VA(0xBE61D0, 0xBF1DA4);      // 1.0f
	public static readonly uint C30 = VA(0xBE66AC, 0xBF2298);      // 30.0f
	public static readonly uint K1000 = VA(0xBE6744, 0xBF2334);    // 1000.0f
	public static readonly uint ROTC = VA(0xBE6620, 0xBF220C);     // 0.1f: held-key camera rotation per 1/30 s
	public static readonly uint SEC30 = VA(0xBF1070, 0xBFCE6C);    // 1/30 s (0.0333f)
	public static readonly uint CAP = VA(0xCB409C, 0xCC7164);      // render fps (30)
	public static readonly uint CAPF = VA(0xCE0DF0, 0xCF37A0);     // (float) render fps, built at startup
	public static readonly uint MSPF_F = VA(0xCE0DF4, 0xCF37A4);   // ms per drawn frame (float), built at startup
	public static readonly uint FPMS = VA(0xCE0DFC, 0xCF37AC);     // frames per ms (0.03): stays
	public static readonly uint SPLF = VA(0xCE0E34, 0xCF37E4);     // seconds per logic frame
	public static readonly uint PFXSEC = VA(0xCE0ED4, 0xCF3888);   // particle texture scroll: seconds per drawn frame
	public static readonly uint SYNCT = VA(0xCE6528, 0xCF8F08);    // W3D sync time (ms)
	public static readonly uint MSPF_I = VA(0xCE690C, 0xCF930C);   // (int) ms per drawn frame
	public static readonly uint START = VA(0x641691, 0x64E0A1), END = VA(0x64178F, 0x64E19F), HOOK = VA(0x64162D, 0x64E03D);   // engine update: sub-frame code, render call
	public static readonly uint BND = VA(0x63EA20, 0x64B290);      // "first drawn frame of a tick" predicate
	public static readonly uint VIEW_IN = VA(0x55E1A0, 0x565CF0), VIEW_OUT = VA(0x55E1D0, 0x565D20);
	public static readonly uint GLIDE = VA(0xC12A40, 0xC20AFC), GLIDE_MIN = VA(0xBE6370, 0xBF1F4C), GLIDE_NEG = VA(0xBF3DBC, 0xBFFC34);
	public static readonly uint F_PART = VA(0x710250, 0x7114B0), F_PULSE = VA(0x5740D0, 0x57B280), F_TINT = VA(0x56AB50, 0x572230), F_STREAM = VA(0x93B5C0, 0x8E03C0), F_SWAY = VA(0x5742B0, 0x57B460);
	public static readonly uint F_SCROLL = VA(0x62B290, 0x639050), SCROLL_SLOT = VA(0xC12858, 0xC20910);
	public static readonly uint SHAKE_CALL = VA(0x62ACC5, 0x638A85), SHAKE_BACK = VA(0x62AC6A, 0x638A2A);
	public static readonly uint FAR1800 = VA(0xC12A2C, 0xC20AE8);

	static byte[] Hex(string s) { var p = s.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); var r = new byte[p.Length]; for (int i = 0; i < p.Length; i++) r[i] = Convert.ToByte(p[i], 16); return r; }
	static byte[] Le32(uint v) { return BitConverter.GetBytes(v); }
	static byte[] Redirect(int op, uint target, uint site, int len, params int[] prefix) {
		var b = new byte[len]; for (int i = 0; i < len; i++) b[i] = 0x90;
		for (int i = 0; i < prefix.Length; i++) b[i] = (byte)prefix[i];
		int at = prefix.Length; b[at] = (byte)op;
		Array.Copy(Le32((uint)((long)target - (site + at + 5))), 0, b, at + 1, 4);
		return b;
	}
	static string CallHex(int op, uint site, uint target) { var b = new byte[5]; b[0] = (byte)op; Array.Copy(Le32((uint)((long)target - (site + 5))), 0, b, 1, 4); var sb = new StringBuilder(); foreach (var x in b) sb.Append(x.ToString("X2")).Append(' '); return sb.ToString(); }
	static float F(Reader rd, uint va) { return BitConverter.ToSingle(rd(va, 4), 0); }

	public static int ZoomStart;
	public static Asm Layout;
	static List<Patch> P;
	// Feature groups that can be left out for testing (-skip sway,turret,interp).
	public static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	static bool On(string g) { return !Skip.Contains(g); }
	static void Code(string what, uint va, string expect, byte[] bytes) { P.Add(new Patch(what, "CODE", va, Hex(expect), bytes)); }
	static void Operand(string what, uint va, uint oldV, uint newV) { P.Add(new Patch(what, "OPERAND", va, Le32(oldV), Le32(newV))); }

	public static List<Patch> Build(int fps, uint BASE, Reader rd, out byte[] section) {
		if (fps < 30 || fps > 240) throw new Exception("fps out of range: " + fps);
		P = new List<Patch>();

		// Held-key zoom: z = m*z -/+ c every 1/30 s -> the same per second at fps steps.
		byte[] zin = rd(VIEW_IN, 43), zout = rd(VIEW_OUT, 43);
		double k = 30.0 / fps;
		double[] zm = new double[2], zc = new double[2];
		byte[][] zf = { zin, zout };
		for (int i = 0; i < 2; i++) {
			if (zf[i][0] != 0x56 || zf[i][14] != 0xD8 || zf[i][15] != 0x0D || zf[i][27] != 0xD8 || zf[i][42] != 0xC3) throw new Exception("zoom function " + i + " is not the expected code");
			double m = F(rd, BitConverter.ToUInt32(zf[i], 16)), cc = F(rd, BitConverter.ToUInt32(zf[i], 29));
			if (Math.Abs(m - (i == 0 ? 0.96 : 1.05)) > 1e-4 || cc != 1.0) throw new Exception("zoom constants differ");
			zm[i] = Math.Pow(m, k); zc[i] = cc * (1 - zm[i]) / (1 - m);
		}
		double glide = F(rd, GLIDE), glideMin = F(rd, GLIDE_MIN);
		if (Math.Abs(glide - 0.08) > 1e-4 || Math.Abs(glideMin - 0.01) > 1e-5 || Math.Abs(F(rd, GLIDE_NEG) + 0.01) > 1e-5) throw new Exception("zoom glide constants differ");
		if (F(rd, C30) != 30f || F(rd, K1000) != 1000f || F(rd, ONE) != 1f || Math.Abs(F(rd, ROTC) - 0.1) > 1e-6 || Math.Abs(F(rd, SEC30) - 1 / 30.0) > 1e-6) throw new Exception("constants differ");

		var c = new Asm(BASE);
		c.Label("D_BND"); c.D32(0);
		c.Label("STEP30"); c.D32(0);
		c.Label("NOW30"); c.D32(0);
		c.Label("NOW30C"); c.D32(0);
		c.Label("CLK"); c.D32(0);
		c.Label("CK_LAST"); c.D32(0);
		c.Label("FRAC30"); c.F32(0f);
		c.Label("DTSEC"); c.F32(1f / fps);
		c.Label("DTMS"); c.F32(1000f / fps);
		c.Label("KSCROLL"); c.F32(30f / fps);
		c.Label("ROTK"); c.F32(0.1f * 30f / fps);
		c.Label("RATIOF"); c.F32(fps / 15f);
		c.Label("SY_LAST"); c.D32(0);
		c.Label("LACC"); c.F32(0f);
		c.Label("LTMP"); c.D32(0);
		c.Label("SCRT"); c.D32(0); c.D32(0);
		c.Label("SW_TAB"); c.D32(0);
		c.Label("T_FRAME"); c.D32(0xFFFFFFFF);
		c.Label("T_INONE"); c.D32(0);
		c.Label("T_SHIFT"); c.D32(0);
		c.Label("T_TIME"); c.D32(0);
		c.Label("FPSC"); c.D32(fps);
		c.Label("MSDIV"); c.D32((uint)(1000 / (int)Math.Round(1000.0 / fps)));
		c.Label("C66"); c.F32(1000f / 15f);
		c.Label("TICK_MS"); c.D32(67);
		c.Label("PHASE"); c.D32(0);
		c.Label("C003"); c.F32(0.03f);
		c.Label("C001"); c.F32(0.01f);
		c.Label("C0001"); c.F32(0.001f);
		c.Label("C1E9"); c.F32(1e9f);
		c.Label("CTICKS"); c.F32(15f);
		c.Label("ALMOST"); c.F32(0.9999f);
		c.Label("FINE"); c.F32(0.24f);
		c.Label("ZIN_M"); c.F32((float)zm[0]);
		c.Label("ZIN_C"); c.F32((float)zc[0]);
		c.Label("ZOUT_M"); c.F32((float)zm[1]);
		c.Label("ZOUT_C"); c.F32((float)zc[1]);
		c.Label("ZSM"); c.F32((float)(1 - Math.Pow(1 - glide, k)));
		c.Label("ZMINP"); c.F32((float)(glideMin * k));
		c.Label("ZMINN"); c.F32((float)(-glideMin * k));
		c.Label("FARC"); c.F32(16384f); // Only used by the independent zoom option.
		c.Align(4096, 0); // RW clocks and RX code have separate pages.
		c.Label("CODE");

		// ---- Before every render call (ESI = engine): interpolation and the per-frame clocks.
		c.Label("ALPHA_HOOK");
		c.Call(TIME);
		c.B(0x50);
		c.B(0x2B, 0x46, 0x6C);
		c.B(0xF3, 0x0F, 0x2A, 0xC0);
		// Use elapsed time only. Predicting a frame here saturates alpha twice per tick.
		c.B(0xF3, 0x0F, 0x5E, 0x05); c.A("C66");
		c.B(0x0F, 0x57, 0xC9);
		c.B(0xF3, 0x0F, 0x5F, 0xC1);
		c.B(0xF3, 0x0F, 0x5D, 0x05); c.D32(ONE);
		// BL is the native or overlay pause flag. Keep interpolation fixed.
		c.B(0x84, 0xDB);
		c.J8(0x75, "KEEP_ALPHA");
		c.B(0xF3, 0x0F, 0x11, 0x46, 0x60);
		c.Label("KEEP_ALPHA");
		c.B(0x58);
		c.B(0x8B, 0xC8);
		c.B(0x2B, 0x0D); c.A("CK_LAST");
		c.B(0xA3); c.A("CK_LAST");
		// Shift the real-time origins across a pause; no catch-up on release.
		c.B(0x84, 0xDB);
		c.J8(0x74, "CLOCK_RUNNING");
		c.B(0xA3); c.A("SY_LAST"); // keep W3D time fixed even if a paused render skips sync
		c.B(0x01, 0x4E, 0x6C);
		c.B(0x01, 0x0D); c.A("T_TIME");
		c.Label("CLOCK_RUNNING");
		c.B(0x85, 0xC9);
		c.J8(0x7D, "H_POS");
		c.B(0x33, 0xC9);
		c.Label("H_POS");
		c.B(0x8B, 0xD1);
		c.B(0x83, 0xFA, 0x21);
		c.J8(0x7E, "H_UIMAX");
		c.B(0xBA, 0x21, 0, 0, 0);
		c.Label("H_UIMAX");
		c.B(0x85, 0xD2);
		c.J8(0x75, "H_UIMIN");
		c.B(0x42);
		c.Label("H_UIMIN");
		c.B(0xF3, 0x0F, 0x2A, 0xC2);
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("DTMS");
		c.B(0x83, 0xF9, 0x64);
		c.J8(0x7E, "H_MAX");
		c.B(0xB9, 100, 0, 0, 0);
		c.Label("H_MAX");
		c.B(0xF3, 0x0F, 0x2A, 0xC1);
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("C003");
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("KSCROLL");
		c.B(0xF3, 0x0F, 0x59, 0x05); c.D32(ROTC);
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("ROTK");
		c.B(0xC6, 0x05); c.A("STEP30"); c.B(0);
		c.B(0x8B, 0x15); c.D32(CLIENT);
		c.B(0x80, 0xBA, 0xC4, 0, 0, 0, 0);
		c.J8(0x75, "H_RUN");
		c.B(0x33, 0xC9);
		c.Label("H_RUN");
		c.B(0xF3, 0x0F, 0x2A, 0xC1);
		c.B(0x0F, 0x28, 0xC8);
		c.B(0xF3, 0x0F, 0x59, 0x0D); c.A("C0001");
		c.B(0xF3, 0x0F, 0x11, 0x0D); c.A("DTSEC");
		c.B(0xF3, 0x0F, 0x10, 0x0D); c.A("C1E9");
		c.B(0x85, 0xC9);
		c.J8(0x74, "H_RATIO");
		c.B(0xF3, 0x0F, 0x10, 0x0D); c.A("C66");
		c.B(0xF3, 0x0F, 0x5E, 0xC8);
		c.Label("H_RATIO");
		c.B(0xF3, 0x0F, 0x11, 0x0D); c.A("RATIOF");
		c.B(0x03, 0x0D); c.A("CLK");
		c.B(0x89, 0x0D); c.A("CLK");
		c.B(0x8B, 0xC1);
		c.B(0xBA, 3, 0, 0, 0);
		c.B(0xF7, 0xE2);
		c.B(0xB9, 100, 0, 0, 0);
		c.B(0xF7, 0xF1);
		c.B(0x3B, 0x05); c.A("NOW30");
		c.B(0x0F, 0x95, 0x05); c.A("STEP30");
		c.B(0xA3); c.A("NOW30");
		c.B(0xF3, 0x0F, 0x2A, 0xC2);
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("C001");
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("FRAC30");
		c.B(0x85, 0xD2);
		c.J8(0x74, "H_CEIL");
		c.B(0x40);
		c.Label("H_CEIL");
		c.B(0xA3); c.A("NOW30C");
		c.B(0x8B, 0x06);
		c.B(0x8B, 0x90, 0x94, 0, 0, 0);
		c.B(0xC3);

		// Replace only the zoom setter's clamp. Preserve script locks, the original
		// limits used for initial height and pitch, and the stock middle button.
		c.Align(16, 0xCC);
		c.Label("FREE_ZOOM");
		c.B(0xF3,0x0F,0x10,0x44,0x24,0x04); // movss xmm0,[esp+4]
		c.B(0xF3,0x0F,0x5F,0x05); c.D32(ONE); // prevent zero/negative camera height
		c.B(0xF3,0x0F,0x11,0x44,0x24,0x04);
		c.B(0xD9,0x44,0x24,0x04,0xC3); // return float in ST(0)

		// ---- Runs logic sub-frames up to EAX (ESI = engine). Sub-frame 3 raises the "new tick" flag.
		c.Align(16, 0xCC);
		c.Label("RUN6");
		c.B(0xB8, 6, 0, 0, 0);
		c.Label("RUN_TO");
		c.B(0x57);
		c.B(0x8B, 0xF8);
		c.Label("RT_LOOP");
		c.B(0x8B, 0x46, 0x58);
		c.B(0x3B, 0xC7);
		c.J8(0x7D, "RT_DONE");
		c.B(0x40);
		c.B(0x89, 0x46, 0x58);
		c.B(0x83, 0xF8, 0x03);
		c.B(0x0F, 0x94, 0x05); c.A("D_BND");
		c.B(0x50);
		c.B(0x8B, 0xCE);
		c.B(0x8B, 0x16);
		c.B(0xFF, 0x92, 0x90, 0, 0, 0);
		c.J8(0xEB, "RT_LOOP");
		c.Label("RT_DONE");
		c.B(0x5F);
		c.B(0xC3);

		// ---- Logic scheduler (jumped to from the engine update, ESI = engine; leaves through END).
		c.Align(16, 0xCC);
		c.Label("SCHED");
		c.B(0x57);
		// Render cost must not change which tick the displayed pose belongs to.
		c.B(0xA1); c.A("CK_LAST");
		c.B(0x8B, 0xF8);
		c.B(0xA1); c.D32(FFG);
		c.B(0x85, 0xC0);
		c.J8(0x74, "S_NOFF");
		c.B(0x80, 0x78, 0x50, 0x00);
		c.J8(0x74, "S_NOFF");
		c.B(0xC6, 0x05); c.A("D_BND"); c.B(0);
		c.B(0x83, 0x7E, 0x58, 0x03);
		c.J8(0x75, "S_FFNEW");
		c.CallL("RUN6");
		c.B(0x8D, 0x47, 0xBE);
		c.B(0x89, 0x46, 0x6C);
		c.JmpL("S_ALPHA");
		c.Label("S_FFNEW");
		c.B(0x8D, 0x47, 0xDF);
		c.B(0x89, 0x46, 0x6C);
		c.JmpL("S_TICK");
		c.Label("S_NOFF");
		c.B(0x8B, 0x46, 0x6C);
		c.B(0x85, 0xC0);
		c.J8(0x75, "S_L1");
		c.B(0x89, 0x7E, 0x6C);
		c.B(0x8B, 0xC7);
		c.Label("S_L1");
		c.B(0x8B, 0xDF);
		c.B(0x2B, 0xD8);
		// Whole-ms clocks round a 60/120 Hz frame down. Accept up to 2 ms
		// early without shifting the accumulated tick origin or speeding up.
		c.B(0x8D, 0x43, 0x02); // lea eax,[ebx+2]
		c.B(0x3B, 0x05); c.A("TICK_MS");
		c.J8(0x7D, "S_NEWF");
		c.B(0xC6, 0x05); c.A("D_BND"); c.B(0);
		c.B(0x83, 0xFB, 0x21);
		c.JccL(0x8C, "S_ALPHA");
		c.B(0x83, 0x7E, 0x58, 0x03);
		c.JccL(0x85, "S_ALPHA");
		c.CallL("RUN6");
		c.JmpL("S_ALPHA");
		c.Label("S_NEWF");
		c.B(0x83, 0x7E, 0x58, 0x02);
		c.J8(0x7C, "S_NOFIN");
		c.CallL("RUN6");
		c.Label("S_NOFIN");
		c.B(0x81, 0xFB, 0x08, 0x01, 0, 0);
		c.J8(0x72, "S_L2");
		c.B(0x89, 0x7E, 0x6C);
		c.J8(0xEB, "S_TICK");
		c.Label("S_L2");
		// Exactly 15 ticks per second: periods of 67, 67, 66 ms.
		c.B(0xA1); c.A("TICK_MS");
		c.B(0x01, 0x46, 0x6C); // add [esi+6c],eax
		c.B(0xA1); c.A("PHASE");
		c.B(0x40, 0x83, 0xF8, 0x03);
		c.J8(0x72, "PHASE_OK");
		c.B(0x33, 0xC0);
		c.Label("PHASE_OK");
		c.B(0xA3); c.A("PHASE");
		c.B(0x83, 0xF8, 0x02);
		c.B(0xB8, 0x42, 0, 0, 0); // eax=66, keep carry
		c.B(0x83, 0xD0, 0x00); // adc eax,0
		c.B(0xA3); c.A("TICK_MS");
		c.Label("S_TICK");
		c.B(0x8B, 0x5E, 0x58);
		c.B(0xFF, 0x46, 0x68);
		c.B(0xC7, 0x46, 0x58, 1, 0, 0, 0);
		c.B(0x6A, 0x01);
		c.B(0x8B, 0xCE);
		c.B(0x8B, 0x16);
		c.B(0xFF, 0x92, 0x90, 0, 0, 0);
		c.B(0x8B, 0x0D); c.D32(CLIENT);
		c.B(0x80, 0xB9, 0xC4, 0, 0, 0, 0);
		c.J8(0x75, "S_L4");
		c.B(0x89, 0x5E, 0x58);
		c.B(0x8D, 0x47, 0xBE);
		c.B(0x89, 0x46, 0x6C);
		c.J8(0xEB, "S_ALPHA");
		c.Label("S_L4");
		c.B(0xB8, 3, 0, 0, 0);
		c.CallL("RUN_TO");
		c.B(0xC6, 0x46, 0x64, 0x01);
		c.B(0xA1); c.A("CTICKS");
		c.B(0x89, 0x46, 0x70);
		c.Label("S_ALPHA");
		c.B(0x8B, 0xC7);
		c.B(0x2B, 0x46, 0x6C);
		c.B(0xF3, 0x0F, 0x2A, 0xC0);
		c.B(0xF3, 0x0F, 0x5E, 0x05); c.A("C66");
		c.B(0x0F, 0x57, 0xC9);
		c.B(0xF3, 0x0F, 0x5F, 0xC1);
		c.B(0xF3, 0x0F, 0x5D, 0x05); c.D32(ONE);
		c.B(0xF3, 0x0F, 0x11, 0x46, 0x60);
		c.Jmp(END);

		// ---- 30 Hz clock readers and gates.
		c.Align(16, 0xCC); c.Label("FLOOR30"); c.B(0xA1); c.A("NOW30"); c.B(0xC3);
		c.Align(16, 0xCC); c.Label("CEIL30"); c.B(0xA1); c.A("NOW30C"); c.B(0xC3);
		var gates = new[] { new object[] { "G_PART", F_PART }, new object[] { "G_PULSE", F_PULSE }, new object[] { "G_TINT", F_TINT }, new object[] { "G_STREAM", F_STREAM } };
		foreach (var g in gates) {
			c.Align(16, 0xCC); c.Label((string)g[0]);
			c.B(0x80, 0x3D); c.A("STEP30"); c.B(0);
			c.Jcc(0x85, (uint)g[1]);
			c.B(0xC3);
		}

		// ---- Camera shake: steps once per 1/30 s, keeps the last offset in between.
		c.Align(16, 0xCC);
		c.Label("SHAKE");
		c.B(0x80, 0x3D); c.A("STEP30"); c.B(0);
		c.J8(0x75, "SH_STEP");
		c.B(0x8B, 0x17);
		c.B(0x8B, 0x82, Ep1 ? 0x50 : 0x4C, 0x01, 0, 0);
		c.B(0x8B, 0xCF);
		c.Jmp(SHAKE_CALL);
		c.Label("SH_STEP");
		c.B(0xF3, 0x0F, 0x10, 0x8E, 0xA8, 0x02, 0, 0);
		c.Jmp(SHAKE_BACK);

		// ---- Vehicle sway: spring steps at 30 Hz; drawn frames get a blend of the last two results.
		c.Align(16, 0xCC);
		c.Label("SWAY");
		c.B(0x53, 0x56, 0x57);
		c.B(0x8B, 0xF1);
		c.B(0xA1); c.A("SW_TAB");
		c.B(0x85, 0xC0);
		c.J8(0x75, "SW_HAVE");
		c.B(0x6A, 0x04);
		c.B(0x68, 0x00, 0x30, 0, 0);
		c.B(0x68, 0x00, 0x00, 0x06, 0);                // PUSH 0x60000                ; 8192 entries x 48 bytes
		c.B(0x6A, 0x00);
		c.B(0xFF, 0x15); c.D32(VALLOC);
		c.B(0x85, 0xC0);
		c.J8(0x75, "SW_STORE");
		c.B(0x8B, 0xCE);
		c.B(0x5F, 0x5E, 0x5B);
		c.Jmp(F_SWAY);
		c.Label("SW_STORE");
		c.B(0xA3); c.A("SW_TAB");
		c.Label("SW_HAVE");
		// Entry: +0 drawable, +4 30 Hz frame of the last step, +8 previous[4], +24 current[4], +40 30 Hz frame last seen.
		// Fix (the earlier table had 2048 slots, address >> 4, no collision handling): two vehicles sharing a slot made
		// one of them lose its sway on every drawn frame without a step (tilted / level at 30 Hz = high-frequency twitch).
		c.B(0x83, 0xEC, 0x10);                          // SUB ESP,16                  ; result of this step
		c.B(0x33, 0xC0);
		c.B(0x89, 0x04, 0x24);
		c.B(0x89, 0x44, 0x24, 0x04);
		c.B(0x89, 0x44, 0x24, 0x08);
		c.B(0x89, 0x44, 0x24, 0x0C);
		c.B(0x54);                                      // PUSH ESP
		c.B(0x8B, 0xCE);                                // MOV ECX,ESI
		c.Call(F_SWAY);                                 // CALL sway step              ; steps once per 1/30 s
		c.B(0x0F, 0xB6, 0xF8);                          // MOVZX EDI,AL                ; stepped?
		c.B(0x8B, 0xCE);                                // MOV ECX,ESI
		c.B(0x8B, 0xC6);                                // MOV EAX,ESI
		c.B(0xC1, 0xE9, 0x04);                          // SHR ECX,4
		c.B(0xC1, 0xE8, 0x11);                          // SHR EAX,17
		c.B(0x33, 0xC8);                                // XOR ECX,EAX
		c.B(0x81, 0xE1, 0xFF, 0x1F, 0, 0);              // AND ECX,0x1FFF              ; home slot
		c.B(0xBA, 0x10, 0, 0, 0);                       // MOV EDX,16                  ; probes
		c.B(0x33, 0xDB);                                // XOR EBX,EBX                 ; free slot seen (none)
		c.Label("SW_PROBE");
		c.B(0x6B, 0xC1, 0x30);                          // IMUL EAX,ECX,48
		c.B(0x03, 0x05); c.A("SW_TAB");                 // ADD EAX,[table]
		c.B(0x39, 0x30);                                // CMP [EAX],ESI
		c.J8(0x74, "SW_FOUND");                         // JE SW_FOUND
		c.B(0x85, 0xDB);                                // TEST EBX,EBX
		c.J8(0x75, "SW_NEXT");                          // JNZ SW_NEXT
		c.B(0x83, 0x38, 0x00);                          // CMP dword [EAX],0
		c.J8(0x74, "SW_CAND");                          // JE SW_CAND                  ; empty
		c.B(0x8B, 0x1D); c.A("NOW30");                  // MOV EBX,[NOW30]
		c.B(0x2B, 0x58, 0x28);                          // SUB EBX,[EAX+40]
		c.B(0x83, 0xFB, 0x08);                          // CMP EBX,8
		c.J8(0x7C, "SW_LIVE");                          // JL SW_LIVE                  ; seen in the last 8/30 s
		c.Label("SW_CAND");
		c.B(0x8B, 0xD8);                                // MOV EBX,EAX
		c.J8(0xEB, "SW_NEXT");
		c.Label("SW_LIVE");
		c.B(0x33, 0xDB);                                // XOR EBX,EBX
		c.Label("SW_NEXT");
		c.B(0x41);                                      // INC ECX
		c.B(0x81, 0xE1, 0xFF, 0x1F, 0, 0);              // AND ECX,0x1FFF
		c.B(0x4A);                                      // DEC EDX
		c.J8(0x75, "SW_PROBE");                         // JNZ SW_PROBE
		c.B(0x85, 0xFF);                                // TEST EDI,EDI                ; not in the table:
		c.JccL(0x84, "SW_FAIL");                        // JZ SW_FAIL                  ; no step, nothing to show
		c.B(0x85, 0xDB);                                // TEST EBX,EBX
		c.J8(0x75, "SW_NEW");                           // JNZ SW_NEW
		c.B(0x8B, 0xCE);                                // MOV ECX,ESI                 ; table full here: take the home slot
		c.B(0x8B, 0xC6);                                // MOV EAX,ESI
		c.B(0xC1, 0xE9, 0x04);                          // SHR ECX,4
		c.B(0xC1, 0xE8, 0x11);                          // SHR EAX,17
		c.B(0x33, 0xC8);                                // XOR ECX,EAX
		c.B(0x81, 0xE1, 0xFF, 0x1F, 0, 0);              // AND ECX,0x1FFF
		c.B(0x6B, 0xD9, 0x30);                          // IMUL EBX,ECX,48
		c.B(0x03, 0x1D); c.A("SW_TAB");                 // ADD EBX,[table]
		c.Label("SW_NEW");
		c.B(0x89, 0x33);                                // MOV [EBX],ESI
		c.B(0xC7, 0x43, 0x04, 0xFE, 0xFF, 0xFF, 0xFF);  // MOV dword [EBX+4],-2        ; no history
		c.J8(0xEB, "SW_ENT");
		c.Label("SW_FOUND");
		c.B(0x8B, 0xD8);                                // MOV EBX,EAX
		c.Label("SW_ENT");
		c.B(0x8B, 0x15); c.A("NOW30");                  // MOV EDX,[NOW30]
		c.B(0x89, 0x53, 0x28);                          // MOV [EBX+40],EDX            ; seen
		c.B(0x85, 0xFF);                                // TEST EDI,EDI
		c.J8(0x74, "SW_NOSTEP");                        // JZ SW_NOSTEP
		c.B(0x8B, 0xC2);
		c.B(0x48);
		c.B(0x39, 0x43, 0x04);
		c.J8(0x75, "SW_FIRST");
		c.B(0x0F, 0x10, 0x43, 0x18);
		c.B(0x0F, 0x11, 0x43, 0x08);
		c.J8(0xEB, "SW_CUR");
		c.Label("SW_FIRST");
		c.B(0x0F, 0x10, 0x04, 0x24);
		c.B(0x0F, 0x11, 0x43, 0x08);
		c.Label("SW_CUR");
		c.B(0x0F, 0x10, 0x04, 0x24);
		c.B(0x0F, 0x11, 0x43, 0x18);
		c.B(0x89, 0x33);
		c.B(0x89, 0x53, 0x04);
		c.J8(0xEB, "SW_BLEND");
		c.Label("SW_NOSTEP");
		c.B(0x39, 0x33);
		c.J8(0x75, "SW_FAIL");
		c.B(0x39, 0x53, 0x04);
		c.J8(0x75, "SW_FAIL");
		c.Label("SW_BLEND");
		c.B(0xF3, 0x0F, 0x10, 0x3D); c.A("FRAC30");
		c.B(0x8B, 0x7C, 0x24, 0x20);
		for (int i = 0; i < 4; i++) {
			c.B(0xF3, 0x0F, 0x10, 0x43, 24 + 4 * i);
			c.B(0xF3, 0x0F, 0x5C, 0x43, 8 + 4 * i);
			c.B(0xF3, 0x0F, 0x59, 0xC7);
			c.B(0xF3, 0x0F, 0x58, 0x43, 8 + 4 * i);
			c.B(0xF3, 0x0F, 0x11, 0x47, 4 * i);
		}
		c.B(0xB0, 0x01);
		c.J8(0xEB, "SW_OUT");
		c.Label("SW_FAIL");
		c.B(0x32, 0xC0);
		c.Label("SW_OUT");
		c.B(0x83, 0xC4, 0x10);
		c.B(0x5F, 0x5E, 0x5B);
		c.B(0xC2, 0x04, 0x00);

		// ---- Turret aim interpolation.
		c.Align(16, 0xCC);
		c.Label("TURR");
		c.B(0x9C, 0x50, 0x51, 0x52);
		c.B(0x8B, 0x0D); c.D32(CLIENT);
		c.B(0x8B, 0x01);
		c.B(0xFF, 0x50, 0x74);
		c.B(0x3B, 0x05); c.A("T_FRAME");
		c.J8(0x74, "T_DONE");
		c.B(0xA3); c.A("T_FRAME");
		c.B(0xA1); c.D32(ENGINE);
		c.B(0x83, 0x78, 0x58, 0x06);
		c.J8(0x75, "T_NOTONE");
		c.B(0x80, 0x3D); c.A("T_INONE"); c.B(0);
		c.J8(0x75, "T_NOSHIFT");
		c.B(0xC6, 0x05); c.A("T_INONE"); c.B(1);
		c.B(0xC6, 0x05); c.A("T_SHIFT"); c.B(1);
		c.B(0xA1); c.A("CK_LAST");
		c.B(0xA3); c.A("T_TIME");
		c.J8(0xEB, "T_DONE");
		c.Label("T_NOTONE");
		c.B(0xC6, 0x05); c.A("T_INONE"); c.B(0);
		c.Label("T_NOSHIFT");
		c.B(0xC6, 0x05); c.A("T_SHIFT"); c.B(0);
		c.Label("T_DONE");
		c.B(0x80, 0x3D); c.A("T_SHIFT"); c.B(0);
		c.J8(0x74, "T_FRAC");
		c.B(0xF3, 0x0F, 0x10, 0x05); c.D32(ONE);
		c.J8(0xEB, "T_OUT");
		c.Label("T_FRAC");
		c.B(0xA1); c.A("CK_LAST");
		c.B(0x2B, 0x05); c.A("T_TIME");
		c.B(0xF3, 0x0F, 0x2A, 0xC0);
		c.B(0xF3, 0x0F, 0x5E, 0x05); c.A("C66");
		c.B(0xF3, 0x0F, 0x5D, 0x05); c.A("ALMOST");
		c.Label("T_OUT");
		c.B(0x5A, 0x59, 0x58, 0x9D);
		c.B(0xC3);

		// ---- Camera pan: scrollBy(delta) gets delta x frame length in 1/30 s.
		c.Align(16, 0xCC);
		c.Label("SCROLLW");
		c.B(0x8B, 0x44, 0x24, 0x04);
		c.B(0xF3, 0x0F, 0x10, 0x00);
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("KSCROLL");
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("SCRT");
		c.B(0xF3, 0x0F, 0x10, 0x40, 0x04);
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("KSCROLL");
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("SCRT", 4);
		c.B(0xC7, 0x44, 0x24, 0x04); c.A("SCRT");
		c.Jmp(F_SCROLL);

		// ---- Held-key zoom: copies of the view's zoomIn / zoomOut with per-frame constants.
		string[][] zooms = { new[] { "ZIN", "ZIN_M", "ZIN_C" }, new[] { "ZOUT", "ZOUT_M", "ZOUT_C" } };
		for (int i = 0; i < 2; i++) {
			c.Align(16, 0xCC);
			c.Label(zooms[i][0]);
			c.Raw(zf[i], 0, 16);
			c.A(zooms[i][1]);
			c.Raw(zf[i], 20, 29);
			c.A(zooms[i][2]);
			c.Raw(zf[i], 33, 43);
		}

		// ---- Frame limiter: carry the fraction of a ms.
		c.Align(16, 0xCC);
		c.Label("LIMR");
		c.B(0xD8, 0x05); c.A("LACC");
		c.B(0xD9, 0xC0);
		c.B(0xDB, 0x1D); c.A("LTMP");
		c.B(0xDA, 0x25); c.A("LTMP");
		c.B(0xD9, 0x1D); c.A("LACC");
		c.B(0x8B, 0x35); c.A("LTMP");
		c.B(0xC3);

		// ---- Construction "now" from the logic clock.
		c.Align(16, 0xCC);
		c.Label("NOWU");
		c.B(0x51);
		c.B(0x8B, 0x0D); c.D32(LOGIC);
		c.B(0xDB, 0x41, 0x50);
		c.B(0xA1); c.D32(ENGINE);
		c.B(0x85, 0xC0);
		c.J8(0x74, "N_NOA");
		c.B(0xD8, 0x40, 0x60);
		c.Label("N_NOA");
		c.B(0xD8, 0x0D); c.D32(SPLF);
		c.B(0xD8, 0x0D); c.D32(K1000);
		c.B(0xD8, 0x0D); c.A("FINE");
		c.B(0x50);
		c.B(0xDB, 0x1C, 0x24);
		c.B(0x58);
		c.B(0x59);
		c.B(0xC3);

		// ---- W3D sync time (model animation, particle clock) in real time.
		c.Align(16, 0xCC);
		c.Label("SYNC_A");
		c.B(0xA1); c.A("CK_LAST"); // same frame time as drawable interpolation
		c.B(0xA3); c.A("SY_LAST");
		c.B(0xA1); c.D32(SYNCT);
		c.B(0x83, 0xC0, 0x21);
		c.B(0xC3);
		c.Align(16, 0xCC);
		c.Label("SYNC_B");
		c.B(0xA1); c.A("CK_LAST"); // same frame time as drawable interpolation
		c.B(0x8B, 0xC8);
		c.B(0x2B, 0x05); c.A("SY_LAST");
		c.B(0x89, 0x0D); c.A("SY_LAST");
		c.B(0x85, 0xF6);
		c.J8(0x74, "SB_HOLD");
		c.B(0x8B, 0x15); c.D32(FFG);
		c.B(0x85, 0xD2);
		c.J8(0x74, "SB_RT");
		c.B(0x80, 0x7A, 0x50, 0x00);
		c.J8(0x74, "SB_RT");
		c.B(0x6B, 0xC6, 0x21);
		c.J8(0xEB, "SB_ADD");
		c.Label("SB_RT");
		c.B(0x85, 0xC0);
		c.J8(0x7E, "SB_HOLD");
		c.B(0x3D, 0xFA, 0, 0, 0);
		c.J8(0x7E, "SB_ADD");
		c.B(0xB8, 0xFA, 0, 0, 0);
		c.Label("SB_ADD");
		c.B(0x03, 0x05); c.D32(SYNCT);
		c.B(0xC3);
		c.Label("SB_HOLD");
		c.B(0xA1); c.D32(SYNCT);
		c.B(0xC3);
		c.Align(16, 0xCC);
		c.Label("END_CODE");
		section = c.Finish();
		Layout = c;

		// =====================================================================================================
		// Patches to the original 1.12 code.
		var jmpSched = new byte[11];
		for (int i = 0; i < jmpSched.Length; i++) jmpSched[i] = 0x90;
		jmpSched[0] = 0xE9; Array.Copy(Le32((uint)((long)c.Addr("SCHED") - (START + 5))), 0, jmpSched, 1, 4);
		P.Add(new Patch("logic scheduler", "FUNC", START, Hex(Sig("0F 57 C9 F3 0F 10 15 D0 61 BE 00", "0F 57 C9 F3 0F 10 15 A4 1D BF 00")), jmpSched));
		Code("render hook: interpolation and clocks", HOOK, "8B 06 8B 90 94 00 00 00", Redirect(0xE8, c.Addr("ALPHA_HOOK"), HOOK, 8));
		var bnd = Hex("80 3D 00 00 00 00 01 0F 94 C0 C3");
		Array.Copy(Le32(c.Addr("D_BND")), 0, bnd, 2, 4);
		P.Add(new Patch("new logic tick = first drawn frame after sub-frames 1-3", "FUNC", BND, Hex(Sig("A1 9C 40 CB 00 33 D2 F7 35 98 40 CB 00", "A1 64 71 CC 00 33 D2 F7 35 60 71 CC 00")), bnd));
		Code("sub-frames are run by the scheduler only", VA(0x655178, 0x6614B8), "0F 8D C2 00 00 00", Hex("E9 C3 00 00 00 90"));

		// Reads of the 30 that mean "frames drawn per second" (the 1.13 list, mapped to 1.12).
		uint[] rate = { VA(0x6686F9, 0x673DD9), VA(0x57FF0A, 0x58831A), VA(0xBB40A8, 0xBBF988), VA(0xBB4108, 0xBBF9E8), VA(0xBB4C29, 0xBC04C9), VA(0x55346C, 0x55AEEC), VA(0x55BCF6, 0x5636F6), VA(0x56B3EF, 0x572B9F), VA(0x56B3F5, 0x572BA5),
			VA(0x62A756, 0x638516), VA(0x62A75C, 0x63851C), VA(0x687EFD, 0x68F58D), VA(0x687F05, 0x68F595), VA(0xA0C1BC, 0xA1C92C), VA(0xA0C1C2, 0xA1C932), VA(0xA1918D, 0xA29B8D), VA(0xA19193, 0xA29B93), VA(0xA19EC8, 0xA2A8F8), VA(0xA26E80, 0xA38840),
			VA(0xA26E86, 0xA38846), VA(0xA28F95, 0xA3AB75), VA(0xA42AD6, 0xA56C96), VA(0xA42ADC, 0xA56C9C), VA(0xA42C50, 0xA56E10), VA(0xA42C56, 0xA56E16), VA(0xA46FFF, 0xA5B99F), VA(0xA47004, 0xA5B9A4), VA(0xA50F18, 0xA67A68), VA(0xA510A8, 0xA67BF8),
			VA(0xAAB97D, 0xABAA7D), VA(0xAAB983, 0xABAA83), VA(0xAADA36, 0xABCB36), VA(0xBB3741, 0xBBEFE1), VA(0xBB5D91, 0xBC1641), VA(0xBB5D97, 0xBC1647) };
		foreach (var r in rate) Operand(string.Format("frame-rate read 0x{0:x}", r), r, CAP, c.Addr(r == VA(0xBB4C29, 0xBC04C9) ? "MSDIV" : "FPSC"));
		// Terrain height smoothing is logic code that reads the float fps: it keeps 30.
		foreach (uint h in new uint[] { VA(0x75442D, 0x767BCD), VA(0x779230, 0x78F350), VA(0x7B700F, 0x7C816F) }) Operand(string.Format("height smoothing keeps 30.0 (0x{0:x})", h), h, CAPF, C30);
		int win = Math.Min(127, Math.Max(6, fps / 5));
		if (On("interp")) foreach (uint w in new uint[] { VA(0x56AD22, 0x572472), VA(0x570C2F, 0x577D1F) }) P.Add(new Patch(string.Format("interpolation window {0} frames (0x{1:x})", win, w), "DATA", w, Hex(Ep1 && w == 0x572472 ? "06 72 0B" : "06 0F 83"), new[] { (byte)win }));
		Code("frame limiter keeps the fraction of a ms", VA(0x668759, 0x673E39), "DF 7C 24 14 8B 74 24 14", Redirect(0xE8, c.Addr("LIMR"), VA(0x668759, 0x673E39), 8));
		{
			var sb = Hex("8B 0D 00 00 00 00 A1 00 00 00 00 0F AF CE 03 C1");
			Array.Copy(Le32(MSPF_I), 0, sb, 2, 4); Array.Copy(Le32(SYNCT), 0, sb, 7, 4);
			P.Add(new Patch("W3D sync time in real time", "CODE", VA(0x63DB71, 0x64A4C1), sb, Redirect(0xE8, c.Addr("SYNC_B"), VA(0x63DB71, 0x64A4C1), 16)));
			var sa = Hex("A1 00 00 00 00 03 05 00 00 00 00");
			Array.Copy(Le32(SYNCT), 0, sa, 1, 4); Array.Copy(Le32(MSPF_I), 0, sa, 7, 4);
			P.Add(new Patch("W3D sync time, fast-forward skipped frame", "CODE", VA(0x63DB2D, 0x64A47D), sa, Redirect(0xE8, c.Addr("SYNC_A"), VA(0x63DB2D, 0x64A47D), 11)));
		}
		Code("particle simulation at 30 Hz", VA(0x63329D, 0x63FCBD), CallHex(0xE8, VA(0x63329D, 0x63FCBD), F_PART), Redirect(0xE8, c.Addr("G_PART"), VA(0x63329D, 0x63FCBD), 5));
		foreach (uint s in new uint[] { VA(0x55B94B, 0x56334B), VA(0x55B9AB, 0x5633AB), VA(0x56FC61, 0x576F91) }) Code(string.Format("fade clock 0x{0:x}", s), s, Sig("8B 0D F0 08 CE 00 8B 01 8B 50 74 FF D2", "8B 0D 98 32 CF 00 8B 01 8B 50 74 FF D2"), Redirect(0xE8, c.Addr("CEIL30"), s, 13));
		foreach (uint s in new uint[] { VA(0x56F905, 0x576F05), VA(0x56F95F, 0x576F5F) }) Code(string.Format("fade clock 0x{0:x}", s), s, Sig("8B 0D F0 08 CE 00 8B 11 8B 42 74 FF D0", "8B 0D 98 32 CF 00 8B 11 8B 42 74 FF D0"), Redirect(0xE8, c.Addr("CEIL30"), s, 13));
		Code("UI animation clock 0x6b7124", VA(0x6F5AA4, 0x6F6774), "8B 42 74 FF D0", Redirect(0xE8, c.Addr("CEIL30"), VA(0x6F5AA4, 0x6F6774), 5));
		Code("UI animation clock 0x6b715e", VA(0x6F5ADE, 0x6F67AE), "8B 42 74 FF D0", Redirect(0xE8, c.Addr("CEIL30"), VA(0x6F5ADE, 0x6F67AE), 5));
		Code("UI animation clock 0x6bacc7", VA(0x6F9387, 0x6F9F77), "8B 42 74 83 C4 10 FF D0", Redirect(0xE8, c.Addr("CEIL30"), VA(0x6F9387, 0x6F9F77), 8, 0x83, 0xC4, 0x10));
		Code("UI animation clock 0x6bad8b", VA(0x6F944B, 0x6FA03B), "8B 50 74 FF D2", Redirect(0xE8, c.Addr("CEIL30"), VA(0x6F944B, 0x6FA03B), 5));
		Code("blink clock", VA(0xAA4517, 0xAB3480), "8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), VA(0xAA4517, 0xAB3480), 7));
		Code("pulse sine clock", VA(0x574136, 0x57B2E6), "8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x574136, 0x57B2E6), 7));
		Code("pulse steps at 30 Hz", VA(0x57BF8F, 0x584053), CallHex(0xE8, VA(0x57BF8F, 0x584053), F_PULSE), Redirect(0xE8, c.Addr("G_PULSE"), VA(0x57BF8F, 0x584053), 5));
		Code("tint envelope steps at 30 Hz", VA(0x57BF88, 0x58404C), CallHex(0xE8, VA(0x57BF88, 0x58404C), F_TINT), Redirect(0xE8, c.Addr("G_TINT"), VA(0x57BF88, 0x58404C), 5));
		Code("tint envelope steps at 30 Hz (second envelope)", VA(0x56FC41, 0x57F231), CallHex(0xE9, VA(0x56FC41, 0x57F231), F_TINT), Redirect(0xE9, c.Addr("G_TINT"), VA(0x56FC41, 0x57F231), 5));
		foreach (uint op in new uint[] { VA(0x71B0AF, 0x72B34F), VA(0x715B07, 0x725927) }) Operand(string.Format("tint envelope length in 1/30 s (0x{0:x})", op), op, CAPF, C30);
		Code("particle system start frame (create)", VA(0x70D8C8, 0x70EB28), "8B 11 8B 42 74 D9 6C 24 20 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x70D8C8, 0x70EB28), 11, 0xD9, 0x6C, 0x24, 0x20));
		Code("particle system start frame (delayed start)", VA(0x70FE2B, 0x71108B), "8B 01 8B 50 74 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x70FE2B, 0x71108B), 7));
		Code("particle system age (event)", VA(0x6FB4D0, 0x6FC150), "8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x6FB4D0, 0x6FC150), 7));
		Code("particle system age (texture scroll)", VA(0x6FC416, 0x6FD096), "8B 11 8B B6 08 01 00 00 8B D8 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x6FC416, 0x6FD096), 15, 0x8B, 0xB6, 0x08, 0x01, 0x00, 0x00, 0x8B, 0xD8));
		Operand("particle texture scroll: seconds per 1/30 s frame", VA(0x6FC43B, 0x6FD0BB), PFXSEC, SEC30);
		Code("tracers step at 30 Hz", VA(0x633865, 0x640285), "8B 01 8B 50 74 89 6C 24 14 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x633865, 0x640285), 11, 0x89, 0x6C, 0x24, 0x14));
		Code("tracer clock (reset)", VA(0x6339FB, 0x64041B), "8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x6339FB, 0x64041B), 7));
		Code("weather lightning steps at 30 Hz", VA(0x617DDC, 0x62459C), "8B 01 8B 50 74 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x617DDC, 0x62459C), 7));
		{
			var mv = Hex("F3 0F 59 05 00 00 00 00"); Array.Copy(Le32(c.Addr("DTSEC")), 0, mv, 4, 4);
			Code("stream points move by real time", VA(0x940C98, 0x8E60C8), Sig("F3 0F 5E 05 F0 0D CE 00", "F3 0F 5E 05 A0 37 CF 00"), mv);
		}
		Code("stream adds a point per 1/30 s", VA(0x940CB4, 0x8E60E4), CallHex(0xE8, VA(0x940CB4, 0x8E60E4), F_STREAM), Redirect(0xE8, c.Addr("G_STREAM"), VA(0x940CB4, 0x8E60E4), 5));
		Code("camera shake steps at 30 Hz", VA(0x62AC62, 0x638A22), Ep1 ? "F3 0F 10 8E A8 02 00 00 8B 17 8B 82 50 01 00 00" : "F3 0F 10 8E A8 02 00 00", Redirect(0xE9, c.Addr("SHAKE"), VA(0x62AC62, 0x638A22), 8));
		Operand("Flash UI advances by the real frame time", VA(0x582C85, 0x58B095), MSPF_F, c.Addr("DTMS"));
		Operand("speech timers count the real frame time (1)", VA(0x57B059, 0x583169), MSPF_F, c.Addr("DTMS"));
		Operand("speech timers count the real frame time (2)", VA(0x57B073, 0x583183), MSPF_F, c.Addr("DTMS"));
		Operand("movie clock: frames x real frame time", VA(0x53E55D, 0x54646D), MSPF_F, c.Addr("DTMS"));
		Operand("movie default step: real frame time", VA(0x55738F, 0x55EDDF), MSPF_F, c.Addr("DTMS"));
		Operand("zoom glide: smallest step (-)", VA(0x62B0A9, 0x638E69), GLIDE_NEG, c.Addr("ZMINN"));
		Operand("zoom glide: smallest step (limit)", VA(0x62B0BD, 0x638E7D), GLIDE_MIN, c.Addr("ZMINP"));
		Operand("zoom glide: share per drawn frame", VA(0x62B0C7, 0x638E87), GLIDE, c.Addr("ZSM"));
		Operand("zoom glide: smallest step (+, zoom)", VA(0x62B0F5, 0x638EB5), GLIDE_MIN, c.Addr("ZMINP"));
		Operand("zoom glide: smallest step (+, pitch)", VA(0x62B15A, 0x638F1A), GLIDE_MIN, c.Addr("ZMINP"));
		if (On("sway")) {
			Code("sway spring steps at 30 Hz", VA(0x5742E1, 0x57B491), Sig("8B 0D F0 08 CE 00 8B 01 8B 50 74 55 FF D2", "8B 0D 98 32 CF 00 8B 01 8B 50 74 55 FF D2"), Redirect(0xE8, c.Addr("FLOOR30"), VA(0x5742E1, 0x57B491), 14, 0x55));
			Code("sway blended every drawn frame", VA(0x5775E7, 0x57F5C7), CallHex(0xE8, VA(0x5775E7, 0x57F5C7), F_SWAY), Redirect(0xE8, c.Addr("SWAY"), VA(0x5775E7, 0x57F5C7), 5));
		}
		if (On("turret")) Code("turret aim interpolation", VA(0x938B82, 0x8DD5D2), "F3 0F 10 40 60", Redirect(0xE8, c.Addr("TURR"), VA(0x938B82, 0x8DD5D2), 5));
		foreach (uint op in new uint[] { VA(0x735145, 0x742245), VA(0x735183, 0x742283), VA(0x7351C3, 0x7422C3) }) Operand(string.Format("construction clock in 1/240 s (0x{0:x})", op), op, FPMS, c.Addr("FINE"));
		Code("construction now from the logic clock", VA(0x7351E6, 0x7422E6), "8B 50 74 D9 6C 24 12 FF D2", Redirect(0xE8, c.Addr("NOWU"), VA(0x7351E6, 0x7422E6), 9, 0xD9, 0x6C, 0x24, 0x12));
		Code("construction now from the logic clock (held)", VA(0x73520B, 0x74230B), Sig("8B 0D F0 08 CE 00 8B 11 8B 42 74 FF D0", "8B 0D 98 32 CF 00 8B 11 8B 42 74 FF D0"), Redirect(0xE8, c.Addr("NOWU"), VA(0x73520B, 0x74230B), 13));
		P.Add(new Patch("camera pan per real time (scrollBy slot)", "DATA", SCROLL_SLOT, Le32(F_SCROLL), Le32(c.Addr("SCROLLW"))));
		Code("held-key zoom in", VA(0xA4A28D, 0xA6081D), Sig("8B 01 8B 90 FC 00 00 00 FF D2", "8B 01 8B 90 00 01 00 00 FF D2"), Redirect(0xE8, c.Addr("ZIN"), VA(0xA4A28D, 0xA6081D), 10));
		Code("held-key zoom out", VA(0xA4A2AD, 0xA6083D), Sig("8B 01 8B 90 00 01 00 00 FF D2", "8B 01 8B 90 04 01 00 00 FF D2"), Redirect(0xE8, c.Addr("ZOUT"), VA(0xA4A2AD, 0xA6083D), 10));
		Operand("held-key camera rotation per real time", VA(0xA4A264, 0xA607F4), ROTC, c.Addr("ROTK"));
		{
			var fake = Hex("BA 00 00 00 00 90"); Array.Copy(Le32(c.Addr("RATIOF") - 0x5C), 0, fake, 1, 4);
			Code("wheel rotation: frames per tick", VA(0x94D8F8, 0x8F2E58), Sig("8B 15 1C 81 CE 00", "8B 15 1C AB CF 00"), fake);
			Code("wheel rotation: frames per tick is a float", VA(0x94D8FE, 0x8F2E5E), "F3 0F 2A 52 5C", Hex("F3 0F 10 52 5C"));
		}
		foreach (uint s in new uint[] { VA(0x77B52E, 0x7917FE), VA(0x77B54E, 0x79181E), VA(0x77B570, 0x791840) }) Code(string.Format("laser clock (start, 0x{0:x})", s), s, "8B 01 8B 50 74 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), s, 7));
		Code("laser clock (update)", VA(0x74C63C, 0x75F88C), "8B 01 8B 50 74 57 8B 7E 04 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), VA(0x74C63C, 0x75F88C), 11, 0x57, 0x8B, 0x7E, 0x04));
		Operand("model transition step per real time", VA(0x931160, 0x8D4570), SEC30, c.Addr("DTSEC"));
		ZoomStart = P.Count;
		if (F(rd, FAR1800) != 1800f) throw new Exception("far plane constant differs");
		Code("manual zoom height", VA(0x62B861, 0x639621), CallHex(0xE8,VA(0x62B861, 0x639621),VA(0x4D54D0, 0x4DB620)),
			Redirect(0xE8, c.Addr("FREE_ZOOM"), VA(0x62B861, 0x639621), 5));
		Operand("far plane (camera)", VA(0x62A3A7, 0x638167), FAR1800, c.Addr("FARC"));
		Operand("far plane (second camera setup)", VA(0x94FDE6, 0x964066), FAR1800, c.Addr("FARC"));
		// Not ported (no confident 1.12 match): toppling-object interpolation, floating text clock.
		return P;
	}
}
