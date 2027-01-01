using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Tailspen.App.Recording;
static class P {
  [DllImport("user32.dll")] static extern nint MonitorFromPoint(long p, uint f);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
  static void Main() {
    Console.WriteLine($"{RuntimeInformation.OSDescription} capture {Windows.Graphics.Capture.GraphicsCaptureSession.IsSupported()}");
    foreach (var (name, card, pieces, small, vbr) in new (string,bool,bool,bool,int?)[] {
      ("card-pieces",true,true,false,1),("nocard-pieces",false,true,false,1),("nocard-pieces-plainrate",false,true,false,null),("nocard-plain",false,false,false,1),("nocard-small",false,true,true,1),("card-small",true,true,true,1) })
      try { Run(name, card, pieces, small, vbr); } catch (Exception e) { Console.WriteLine($"{name}: {e.Message} {e.StackTrace}"); }
  }
  static void Run(string name, bool card, bool pieces, bool small, int? vbr) {
    using var g = new Graphics();
    using var s = new ScreenSource(g, MonitorFromPoint(0, 1));
    int w = s.Width & ~1, h = s.Height & ~1;
    Console.WriteLine($"{name}: screen {w}x{h} software {g.IsSoftware}");
    string path = Path.GetFullPath(name + ".mp4");
    using (var f = new VideoFile(path, g, w, h, small ? w/2 : w, small ? h/2 : h, 3_000_000, card, pieces, vbr)) {
      var c = Stopwatch.StartNew(); double worst = 0; 
      var sound = new short[1600*2];
      for (int i = 0; i < 150; i++) {
        while (c.Elapsed.TotalSeconds < i/30.0) Thread.Sleep(1);
        SetCursorPos(100 + i*4, 300);
        if (i % 30 == 0) Console.Write($"[{i}]");
        var t = Stopwatch.StartNew();
        nint p = g.CreatePicture(w, h); s.CopyTo(p); f.WritePicture(p, TimeSpan.FromSeconds(i/30.0)); Marshal.Release(p);
        for (int k = 0; k < 1600; k++) sound[2*k] = sound[2*k+1] = (short)(i%30<2 ? 8000*Math.Sin((i*1600+k)*0.0576) : 0);
        f.WriteSound(sound, TimeSpan.FromSeconds(i/30.0));
        worst = Math.Max(worst, t.Elapsed.TotalMilliseconds);
        if (i == 120) Console.WriteLine($" size so far {new FileInfo(path).Length}");
      }
      Console.WriteLine($" {c.Elapsed.TotalSeconds:F2}s worst {worst:F0}ms, {s.Pictures} new pictures");
      f.Finish();
    }
    byte[] b = File.ReadAllBytes(path);
    Console.WriteLine($"{name}: {b.Length} bytes");
    if (b.Length < 1_500_000) { Console.WriteLine($"BEGIN {name}"); string t = Convert.ToBase64String(b); for (int i = 0; i < t.Length; i += 4000) Console.WriteLine(t.Substring(i, Math.Min(4000, t.Length-i))); Console.WriteLine("END"); }
  }
}
