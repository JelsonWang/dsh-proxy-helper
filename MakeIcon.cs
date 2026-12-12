using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Collections.Generic;
using System.IO;

internal static class MakeIcon
{
    public static void Main()
    {
        var sizes=new int[]{16,24,32,48,64,128,256};
        var parts=new List<byte[]>();
        foreach(int s in sizes)
        {
            using(var bitmap=new Bitmap(s,s,PixelFormat.Format32bppArgb))
            using(var g=Graphics.FromImage(bitmap))
            using(var path=new GraphicsPath())
            using(var fill=new SolidBrush(Color.FromArgb(0,111,112)))
            using(var mint=new SolidBrush(Color.FromArgb(163,247,201)))
            using(var pen=new Pen(Color.White,3.5f))
            using(var ms=new MemoryStream())
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.ScaleTransform(s/48f,s/48f);
                path.AddArc(1,1,24,24,180,90);
                path.AddArc(23,1,24,24,270,90);
                path.AddArc(23,23,24,24,0,90);
                path.AddArc(1,23,24,24,90,90);
                path.CloseFigure();
                g.FillPath(fill,path);
                pen.StartCap=pen.EndCap=LineCap.Round;
                pen.LineJoin=LineJoin.Round;
                g.DrawLine(pen,15,32,28,32);
                g.DrawBezier(pen,28,32,39,32,39,16,28,16);
                g.DrawLine(pen,28,16,18,16);
                g.DrawLines(pen,new[]{new Point(23,10),new Point(17,16),new Point(23,22)});
                g.FillEllipse(mint,9,27,10,10);
                bitmap.Save(ms,ImageFormat.Png);
                parts.Add(ms.ToArray());
            }
        }
        using(var f=new BinaryWriter(File.Create("DSHProxy.ico")))
        {
            f.Write((short)0); f.Write((short)1); f.Write((short)sizes.Length);
            int offset=6+16*sizes.Length;
            for(int i=0;i<sizes.Length;i++)
            {
                int sz=sizes[i];
                f.Write((byte)sz); f.Write((byte)sz); f.Write((short)0); f.Write((short)1); f.Write((short)32);
                f.Write(parts[i].Length); f.Write(offset); offset+=parts[i].Length;
            }
            foreach(var b in parts) f.Write(b);
        }
    }
}
