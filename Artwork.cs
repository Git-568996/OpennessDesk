using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Developer-only generator for the multi-resolution Windows icon. Not included in the application.
internal static class Artwork
{
    private static byte[] Draw(int size)
    {
        const int side = 512;
        using (var art = new Bitmap(side, side, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(art))
        using (var tile = new GraphicsPath())
        using (var shade = new LinearGradientBrush(new Point(0, 0), new Point(60, 68),
            Color.FromArgb(0, 183, 163), Color.FromArgb(0, 69, 98)))
        using (var socket = new SolidBrush(Color.FromArgb(0, 113, 124)))
        using (var contact = new Pen(Color.FromArgb(255, 204, 78), 5.5f))
        using (var lead = new Pen(Color.White, 6.5f))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(side / 64f, side / 64f);
            tile.AddArc(1, 1, 27, 27, 180, 90);
            tile.AddArc(36, 1, 27, 27, 270, 90);
            tile.AddArc(36, 36, 27, 27, 0, 90);
            tile.AddArc(1, 36, 27, 27, 90, 90);
            tile.CloseFigure();
            g.FillPath(shade, tile);
            g.TranslateTransform(32, 32);
            g.RotateTransform(38);
            lead.StartCap = lead.EndCap = LineCap.Round;
            contact.StartCap = contact.EndCap = LineCap.Round;
            g.DrawLine(contact, -7, -21, -7, -11);
            g.DrawLine(contact, 7, -21, 7, -11);
            g.DrawBezier(lead, 0, 10, 0, 23, -16, 23, -16, 11);
            g.FillEllipse(Brushes.White, -13, -13, 26, 26);
            g.FillRectangle(Brushes.White, -13, -10, 26, 11);
            g.DrawLine(lead, -13, -9, 13, -9);
            g.FillEllipse(socket, -3.7f, -3.2f, 7.4f, 7.4f);
            using (var frame = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (var layer = Graphics.FromImage(frame))
            using (var encoded = new MemoryStream())
            {
                layer.InterpolationMode = InterpolationMode.HighQualityBicubic;
                layer.PixelOffsetMode = PixelOffsetMode.Half;
                layer.DrawImage(art, new Rectangle(0, 0, size, size));
                frame.Save(encoded, ImageFormat.Png);
                return encoded.ToArray();
            }
        }
    }

    public static void Main(string[] args)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
        var frames = Array.ConvertAll(sizes, Draw);
        using (var output = new BinaryWriter(File.Create(args[0])))
        {
            output.Write((short)0);
            output.Write((short)1);
            output.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; ++i)
            {
                output.Write((byte)sizes[i]);
                output.Write((byte)sizes[i]);
                output.Write((short)0);
                output.Write((short)1);
                output.Write((short)32);
                output.Write(frames[i].Length);
                output.Write(offset);
                offset += frames[i].Length;
            }
            foreach (byte[] png in frames) output.Write(png);
        }
    }
}
