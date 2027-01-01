using System.IO;
using System.Diagnostics;
using Tailspen.App;
using Tailspen.App.Recording;
using WF = System.Windows.Forms;
static class P {
  static WF.Form form = null!;
  [STAThread] static void Main() {
    var mics = SoundSource.Microphones();
    foreach (var m in mics) Console.WriteLine($"mic {m.Name} {m.Id}");
    var ui = new Thread(() => { form = new WF.Form { Text = "flash", BackColor = System.Drawing.Color.Black, TopMost = true, FormBorderStyle = WF.FormBorderStyle.None, Bounds = new(0,0,1024,768) }; form.Show(); WF.Application.Run(form); });
    ui.SetApartmentState(ApartmentState.STA); ui.Start(); Thread.Sleep(1000);
    Test("voice", new(new Native.POINT{X=50,Y=50}, mics.FirstOrDefault()?.Id, false, true, Path.GetFullPath("out1")), true);
    Test("computer", new(new Native.POINT{X=50,Y=50}, null, true, true, Path.GetFullPath("out2")), false);
    var bad = new Recorder(new(new Native.POINT{X=50,Y=50}, "{0.0.1.00000000}.{nothing}", false, true, Path.GetFullPath("out3")));
    try { bad.Started.Wait(8000); Console.WriteLine("BAD MIC STARTED"); } catch (Exception e) { Console.WriteLine("bad mic: " + e.InnerException?.Message); }
    form.Invoke(form.Close);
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
    foreach (var (f, k) in l.Files.Select((f,k)=>(f,k))) { byte[] b = File.ReadAllBytes(f); Console.WriteLine($"{b.Length} bytes"); if (b.Length > 2500000) continue; Console.WriteLine($"BEGIN {name}{k}"); string s = Convert.ToBase64String(b); for (int i = 0; i < s.Length; i += 4000) Console.WriteLine(s.Substring(i, Math.Min(4000, s.Length-i))); Console.WriteLine("END"); }
  }
}
