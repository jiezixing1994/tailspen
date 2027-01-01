using System.IO;
using System.Diagnostics;
using Tailspen.App;
using Tailspen.App.Recording;
using WF = System.Windows.Forms;
static class P {
  static WF.Form form = null!;
  static string Mon = Screens.NameAt(50,50)!; static void Alt0() { foreach (var (scan, up) in new (ushort,bool)[] { (0x38,false),(0x0B,false),(0x0B,true),(0x38,true) }) { var i = new Native.INPUT { Type = 1 }; i.Data.Key = new Native.KEYBDINPUT { Scan = scan, Flags = 8u | (up ? 2u : 0) }; Native.SendInput(1, i, System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>()); Thread.Sleep(50); } }
  static void Pwsh(string c) => Process.Start(new ProcessStartInfo("pwsh", ["-NoProfile", "-Command", c]))!.WaitForExit();
  static void Crash(string exe) {
    string folder = Path.GetFullPath("crash"); Directory.CreateDirectory(Log.Folder);
    File.WriteAllText(Path.Combine(Log.Folder, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new { RecordMicrophone = "", LessonFolder = folder }));
    var p = Process.Start(exe); Thread.Sleep(6000); Alt0(); Thread.Sleep(1000); Alt0(); Thread.Sleep(7000);
    p.Kill(); p.WaitForExit(); foreach (var f in Directory.GetFiles(folder)) Console.WriteLine($"after the crash: {Path.GetFileName(f)} {new FileInfo(f).Length}");
    p = Process.Start(exe); Thread.Sleep(6000); foreach (var f in Directory.GetFiles(folder)) Console.WriteLine($"after the next start: {Path.GetFileName(f)} {new FileInfo(f).Length}");
    p.Kill();
  }
  static void Lost(string mic) {
    int loud = 0; var parts = new List<string>();
    using (var raw = new SoundSource(mic, (s, at) => { float m = 0; foreach (var v in s) m = Math.Max(m, Math.Abs(v)); if (m > 0.1f) { loud++; parts.Add($"{at.TotalSeconds % 100:F3}"); } })) {
      raw.Opened.Wait(4000); var pl = new System.Media.SoundPlayer(new MemoryStream(Beep())); pl.Load(); for (int i = 0; i < 4; i++) { Thread.Sleep(1000); pl.Play(); } Thread.Sleep(1000); }
    Console.WriteLine($"raw loud packets {loud}: {string.Join(" ", parts)}");
    var r = new Recorder(new(Mon, mic, false, true, Path.GetFullPath("out4"))); r.Started.Wait(8000); Thread.Sleep(1000);
    Console.WriteLine($"works {r.VoiceSource?.Works}"); Pwsh("Stop-Service audiosrv -Force"); Thread.Sleep(1500);
    Console.WriteLine($"unplugged: works {r.VoiceSource?.Works} stuck {r.IsStuck}"); Pwsh("Start-Service audiosrv"); Thread.Sleep(4000);
    Console.WriteLine($"plugged in: works {r.VoiceSource?.Works} length {r.Length}"); r.Stop(); Console.WriteLine($"{r.Finished.Result.Files.Count} files, {r.Finished.Result.Problem}");
  }
  [STAThread] static void Main(string[] args) {
    if (args is ["beep"]) { var pl = new System.Media.SoundPlayer(new MemoryStream(Beep())); pl.Load(); for (int i = 0; i < 400; i++) { pl.Play(); Thread.Sleep(300); } return; }
    if (args is ["long"]) {
      var ui2 = new Thread(() => { form = new WF.Form { BackColor = System.Drawing.Color.Black, TopMost = true, FormBorderStyle = WF.FormBorderStyle.None, Bounds = new(0,0,1024,768) }; form.Show(); WF.Application.Run(form); }); ui2.SetApartmentState(ApartmentState.STA); ui2.Start(); Thread.Sleep(1000);
      var r = new Recorder(new(Mon, SoundSource.Microphones()[0].Id, true, true, Path.GetFullPath("long"))); r.Started.Wait(9000);
      var pl = new System.Media.SoundPlayer(new MemoryStream(Beep())); pl.Load(); var c = Stopwatch.StartNew();
      for (int i = 0; i < 49; i++) { while (c.Elapsed.TotalSeconds < 1 + i * 10) Thread.Sleep(1); form.BeginInvoke(() => form.BackColor = System.Drawing.Color.White); pl.Play(); Thread.Sleep(100); form.BeginInvoke(() => form.BackColor = System.Drawing.Color.Black);
        if (i % 8 == 0) { var me = Process.GetCurrentProcess(); Console.WriteLine($"{c.Elapsed.TotalSeconds:F0} s: memory {me.PrivateMemorySize64 / 1e6:F0} MB, handles {me.HandleCount}, file {r.Bytes / 1e6:F1} MB, length {r.Length}"); } }
      Thread.Sleep(1000); r.Stop(); var l = r.Finished.Result; Console.WriteLine($"{l.Length} {l.Problem} {l.Files.Count}"); form.Invoke(form.Close);
      string b64 = Convert.ToBase64String(File.ReadAllBytes(l.Files[0])); Console.WriteLine("BEGIN long"); for (int i = 0; i < b64.Length; i += 8000) Console.WriteLine(b64.Substring(i, Math.Min(8000, b64.Length - i))); Console.WriteLine("END"); return; }
    if (args.Length > 0) { Crash(args[0]); return; }
    var mics = SoundSource.Microphones();
    foreach (var m in mics) Console.WriteLine($"mic {m.Name} {m.Id}");
    var ui = new Thread(() => { form = new WF.Form { Text = "flash", BackColor = System.Drawing.Color.Black, TopMost = true, FormBorderStyle = WF.FormBorderStyle.None, Bounds = new(0,0,1024,768) }; form.Show(); WF.Application.Run(form); });
    ui.SetApartmentState(ApartmentState.STA); ui.Start(); Thread.Sleep(1000);
    Test("voice", new(Mon, mics.FirstOrDefault()?.Id, false, true, Path.GetFullPath("out1")), true);
    Test("computer", new(Mon, null, true, true, Path.GetFullPath("out2")), false);
    var bad = new Recorder(new(Mon, "{0.0.1.00000000}.{nothing}", false, true, Path.GetFullPath("out3")));
    try { bad.Started.Wait(8000); Console.WriteLine("BAD MIC STARTED"); } catch (Exception e) { Console.WriteLine("bad mic: " + e.InnerException?.Message); }
    form.Invoke(form.Close);
    if (mics.Count > 0) Lost(mics[0].Id);
    if (File.Exists(Path.Combine(Log.Folder, "log.txt"))) Console.WriteLine(File.ReadAllText(Path.Combine(Log.Folder, "log.txt")));
  }
  static byte[] Beep() { int n = 4800; var ms = new MemoryStream(); var w = new BinaryWriter(ms); w.Write("RIFF"u8); w.Write(36+n*4); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(48000); w.Write(192000); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(n*4); for (int i=0;i<n;i++){ short v=(short)(12000*Math.Sin(i*2*Math.PI*1000/48000)); w.Write(v); w.Write(v);} return ms.ToArray(); }
  static void Test(string name, LessonOptions o, bool full) {
    var r = new Recorder(o);
    try { r.Started.Wait(10000); } catch (Exception e) { Console.WriteLine($"{name} did not start: {e.InnerException?.Message}"); return; }
    var player = new System.Media.SoundPlayer(new MemoryStream(Beep())); player.Load();
    var c = Stopwatch.StartNew(); var cpu = Process.GetCurrentProcess().TotalProcessorTime;
    void Flash() { form.BeginInvoke(() => form.BackColor = System.Drawing.Color.White); player.Play(); Thread.Sleep(100); form.BeginInvoke(() => form.BackColor = System.Drawing.Color.Black); }
    void Until(double s) { while (c.Elapsed.TotalSeconds < s) Thread.Sleep(1); }
    for (int i = 0; i < (full ? 12 : 4); i++) {
      Until(1 + i);
      if (full && i == 4) { r.Pause(); Console.WriteLine($"paused at {r.Length}"); }
      if (full && i == 7) { r.Resume(); Until(7.4); }
      if (full && i == 9) { r.SetMuted(true); Thread.Sleep(200); }
      if (full && i == 11) { r.SetMuted(false); Until(11.9); }
      if (i == 2) Console.WriteLine($"{name}: level {r.VoiceSource?.TakeLevel()} bytes {r.Bytes} stuck {r.IsStuck}");
      Console.WriteLine($"flash at video time {r.Length.TotalSeconds:F3} paused {r.IsPaused} muted {r.IsMuted} mic open {r.VoiceSource is not null}");
      Flash();
    }
    Thread.Sleep(600);
    Console.WriteLine($"{name}: cpu {(Process.GetCurrentProcess().TotalProcessorTime-cpu).TotalSeconds/c.Elapsed.TotalSeconds:P0}");
    var t = Stopwatch.StartNew(); r.Stop(); var l = r.Finished.Result;
    Console.WriteLine($"{name}: {l.Length} {l.Problem} files {string.Join(",", l.Files.Select(Path.GetFileName))} stopping took {t.ElapsedMilliseconds} ms");
    foreach (var (f, k) in l.Files.Select((f,k)=>(f,k))) { byte[] b = File.ReadAllBytes(f); Console.WriteLine($"{b.Length} bytes"); if (true) continue; Console.WriteLine($"BEGIN {name}{k}"); string s = Convert.ToBase64String(b); for (int i = 0; i < s.Length; i += 4000) Console.WriteLine(s.Substring(i, Math.Min(4000, s.Length-i))); Console.WriteLine("END"); }
  }
}
