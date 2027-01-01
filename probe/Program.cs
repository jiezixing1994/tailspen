using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Tailspen.App.Recording;
static class P {
  [DllImport("user32.dll")] static extern nint MonitorFromPoint(long p, uint f);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
  static void Main() {
    foreach (var (name, card, mode) in new[] { ("a-card",true,0),("b-card",true,1),("c-card",true,2),("a-soft",false,0),("b-soft",false,1),("c-soft",false,2) })
      try { Run(name, card, mode); } catch (Exception e) { Console.WriteLine($"{name}: {e.Message} {e.StackTrace}"); }
  }
  static void Run(string name, bool card, int mode) {
    using var g = new Graphics();
    using var s = new ScreenSource(g, MonitorFromPoint(0, 1));
    int w = s.Width & ~1, h = s.Height & ~1;
    string path = Path.GetFullPath(name + ".mp4");
    using (var f = new VideoFile(path, g, w, h, 320, 240, 200_000, card)) {
      var sound = new short[1600*2];
      for (int i = 0; i < 180; i++) {   // 6 s, pictures 60..119 and 130..132 missing
        bool gap = i is >= 60 and < 120 or >= 130 and < 133;
        var at = TimeSpan.FromSeconds(i/30.0);
        if (!gap) {
          double len = mode == 1 ? (i == 59 ? 61 : i == 129 ? 4 : 1) : 1;
          nint p = g.CreatePicture(w, h); s.CopyTo(p); f.WritePicture(p, at, TimeSpan.FromSeconds(len/30)); Marshal.Release(p);
        } else if (mode == 2) f.Gap(at);
        f.WriteSound(sound, at);
        if (!gap) Thread.Sleep(10);
      }
      f.Finish();
    }
    byte[] b = File.ReadAllBytes(path);
    Console.WriteLine($"{name}: {b.Length} bytes");
    Console.WriteLine($"BEGIN {name}"); string t = Convert.ToBase64String(b); for (int i = 0; i < t.Length; i += 4000) Console.WriteLine(t.Substring(i, Math.Min(4000, t.Length-i))); Console.WriteLine("END");
  }
}
