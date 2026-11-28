using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;

public static class IconGen
{
    public static void Main(string[] args)
    {
        string pngPath = args[0], icoPath = args[1];
        int S = 256;
        using (var bmp = new Bitmap(S, S))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                var rect = new Rectangle(14, 14, S - 28, S - 28);
                using (var path = Round(rect, 52))
                using (var lg = new LinearGradientBrush(rect, Color.FromArgb(255, 74, 122, 255), Color.FromArgb(255, 150, 88, 255), 45f))
                {
                    g.FillPath(lg, path);
                    using (var pen = new Pen(Color.FromArgb(60, 255, 255, 255), 2f)) g.DrawPath(pen, path);
                }
                var b = new Rectangle(58, 74, 140, 94);
                using (var bp = Round(b, 30))
                {
                    g.FillPath(Brushes.White, bp);
                    g.FillPolygon(Brushes.White, new Point[] { new Point(96, 158), new Point(96, 192), new Point(126, 164) });
                }
                using (var f = new Font("Segoe UI", 58, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (var br = new SolidBrush(Color.FromArgb(255, 84, 96, 240)))
                    g.DrawString("W", f, br, new RectangleF(58, 68, 140, 96), sf);
            }
            bmp.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
        }
        var png = File.ReadAllBytes(pngPath);
        using (var fs = new FileStream(icoPath, FileMode.Create))
        {
            fs.Write(new byte[] { 0, 0, 1, 0, 1, 0 }, 0, 6);
            fs.WriteByte(0); fs.WriteByte(0); fs.WriteByte(0); fs.WriteByte(0);
            fs.Write(new byte[] { 1, 0, 32, 0 }, 0, 4);
            fs.Write(BitConverter.GetBytes(png.Length), 0, 4);
            fs.Write(BitConverter.GetBytes(22), 0, 4);
            fs.Write(png, 0, png.Length);
        }
    }

    static GraphicsPath Round(Rectangle r, int rad)
    {
        var p = new GraphicsPath();
        int d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
