# Helpers for driving and photographing only Burrow's own windows, never the rest of the screen.
Add-Type -ReferencedAssemblies System.Drawing @'
using System;using System.Drawing;using System.Runtime.InteropServices;
public static class W{
 [StructLayout(LayoutKind.Sequential)]public struct RECT{public int L,T,R,B;}
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern IntPtr FindWindow(string c,string t);
 [DllImport("user32.dll")]public static extern bool GetWindowRect(IntPtr h,out RECT r);
 [DllImport("user32.dll")]public static extern bool PrintWindow(IntPtr h,IntPtr dc,uint f);
 [DllImport("user32.dll")]public static extern bool PostMessage(IntPtr h,int m,IntPtr w,IntPtr l);
 [DllImport("user32.dll")]public static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern int RegisterWindowMessage(string n);
 [DllImport("user32.dll")]public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
 [DllImport("user32.dll")]public static extern IntPtr GetForegroundWindow();
 public static void Shot(IntPtr h,string f){RECT r;GetWindowRect(h,out r);using(var b=new Bitmap(r.R-r.L,r.B-r.T)){using(var g=Graphics.FromImage(b)){var dc=g.GetHdc();PrintWindow(h,dc,2);g.ReleaseHdc(dc);}b.Save(f);}}
 static IntPtr At(int x,int y){return (IntPtr)((y<<16)|(x&0xFFFF));}
 public static void Hover(IntPtr h,int x,int y){SendMessage(h,0x200,IntPtr.Zero,At(x,y));}
 public static void Click(IntPtr h,int x,int y){Hover(h,x,y);SendMessage(h,0x201,(IntPtr)1,At(x,y));SendMessage(h,0x202,IntPtr.Zero,At(x,y));}
}
'@
[void][W]::SetProcessDpiAwarenessContext([IntPtr](-4))
function Wait-Window($title, $seconds = 15) { $t = [Diagnostics.Stopwatch]::StartNew(); while ($t.Elapsed.TotalSeconds -lt $seconds) { $h = [W]::FindWindow([NullString]::Value, $title); if ($h -ne [IntPtr]::Zero) { return $h }; Start-Sleep -Milliseconds 15 }; throw "No window: $title" }
