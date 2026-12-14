using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using clearlyFPS;

class AppIcon {
    static void Main(){
        int[] sizes={16,24,32,48,64,128,256};
        var png=new List<byte[]>();
        foreach(int size in sizes) {
            using(var b=new Bitmap(size,size))
            using(var buf=new MemoryStream()){
                using(var g=Graphics.FromImage(b)){
                    Glass.Prepare(g);g.ScaleTransform(size/48f,size/48f);
                    Glass.Box(g,1,1,46,46,14,Glass.C(0x535663),Glass.C(0x242433),Glass.A(0),64);
                    Glass.Rim(g,1,1,46,46,14);
                    Glass.Logo(g,6,6,36);
                }
                b.Save(buf,ImageFormat.Png);
                png.Add(buf.ToArray());
            }
        }
        using(var f=new BinaryWriter(File.Create("clearlyFPS.ico"))){
            f.Write((short)0);f.Write((short)1);f.Write((short)sizes.Length);
            int offset=6+16*sizes.Length;
            for(int i=0;i<sizes.Length;i++){
                f.Write((byte)sizes[i]);f.Write((byte)sizes[i]);
                f.Write((short)0);f.Write((short)1);f.Write((short)32);
                f.Write(png[i].Length);f.Write(offset);offset+=png[i].Length;
            }
            foreach(var data in png) f.Write(data);
        }
    }
}
