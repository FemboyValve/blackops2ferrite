using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
namespace T6.Content;

/// <summary>Original MatrixInverse44 / XMMatrixInverse SSE owner.
/// Row layout and instruction order follow the original XNA Math implementation.</summary>
internal static class T6DpvsPortalMatrix
{
    internal static float[] Inverse(float[] source)
    {
        if (source.Length != 16) throw new ArgumentException("Inverse requires sixteen matrix values");
        if (!Sse.IsSupported) throw new PlatformNotSupportedException("Original inverse requires SSE");
        var output = new float[16];
        Inverse(source, output);
        return output;
    }
    // Fixed-storage entry for camera capability admission. The SSE instruction
    // order below is shared with the existing ordinary/oracle inverse owner.
    internal static void Inverse(ReadOnlySpan<float> source, Span<float> output)
    {
        if (source.Length != 16 || output.Length != 16) throw new ArgumentException("Inverse requires sixteen matrix values");
        if (!Sse.IsSupported) throw new PlatformNotSupportedException("Original inverse requires SSE");
  
  
  
  
  
  Vector128<float> x0;
  Vector128<float> x1;
  Vector128<float> x2;
  Vector128<float> x3;
  Vector128<float> x4;
  Vector128<float> x5;
  Vector128<float> x6;
  Vector128<float> x7;
  Vector128<float> s00;
  Vector128<float> s10;
  Vector128<float> s20;
  Vector128<float> s30;
  Vector128<float> s40;
  Vector128<float> s50;
  Vector128<float> s60;
  Vector128<float> s70;
  Vector128<float> s80;
  Vector128<float> sa0;

  x0 = Read(source, 0 * 4);
  x1 = Read(source, 1 * 4);
  x3 = Read(source, 3 * 4);
  x6 = Sse.Shuffle(x0,x1,0x44);
  x0 = Sse.Shuffle(x0,x1,0xee);
  x2 = x0;
  x0 = Read(source, 2 * 4);
  x1 = Sse.Shuffle(x0,x3,0x44);
  x0 = Sse.Shuffle(x0,x3,0xee);
  x3 = x0;
  x0 = x6;
  x6 = Sse.Shuffle(x6,x1,0xdd);
  x0 = Sse.Shuffle(x0,x1,0x88);
  x1 = Sse.Shuffle(x2,x3,0x88);
  x2 = Sse.Shuffle(x2,x3,0xdd);
  sa0 = x6;
  x4 = Sse.Shuffle(x1,x1,0xee);
  x3 = Sse.Shuffle(x2,x2,0x50);
  x4 = Sse.Multiply(x4,x3);
  x3 = Sse.Shuffle(x2,x2,0xee);
  x5 = Sse.Shuffle(x1,x1,0x50);
  x3 = Sse.Multiply(x3,x5);
  x3 = Sse.Subtract(x3,x4);
  x4 = Sse.Shuffle(x6,x6,0x50);
  x5 = Sse.Shuffle(x0,x0,0xee);
  x5 = Sse.Multiply(x5,x4);
  x4 = Sse.Shuffle(x6,x6,0xee);
  x7 = Sse.Shuffle(x0,x0,0x50);
  x4 = Sse.Multiply(x4,x7);
  x4 = Sse.Subtract(x4,x5);
  x7 = Sse.Shuffle(x1,x0,0xdd);
  x5 = Sse.Shuffle(x2,x6,0x88);
  x7 = Sse.Multiply(x7,x5);
  x5 = Sse.Shuffle(x2,x6,0xdd);
  x6 = Sse.Shuffle(x1,x0,0x88);
  x5 = Sse.Multiply(x5,x6);
  x5 = Sse.Subtract(x5,x7);
  x6 = Sse.Shuffle(x3,x5,0x5d);
  s20 = x6;
  x6 = Sse.Shuffle(x6,x3,0x32);
  s60 = x6;
  x6 = Sse.Shuffle(x4,x5,0xfd);
  s00 = x6;
  x6 = Sse.Shuffle(x6,x4,0x32);
  s10 = x6;
  x6 = Sse.Shuffle(sa0,sa0,0x49);
  x6 = Sse.Multiply(x6,s60);
  s30 = x6;
  x6 = Sse.Shuffle(s20,x3,0x99);
  x7 = Sse.Shuffle(x0,x0,0x12);
  x6 = Sse.Multiply(x6,x7);
  s70 = x6;
  x6 = Sse.Shuffle(x2,x2,0x49);
  x6 = Sse.Multiply(x6,s10);
  s50 = x6;
  x6 = s00;
  x7 = x1;
  s80 = x5;
  x6 = Sse.Shuffle(x6,x4,0x99);
  x7 = Sse.Shuffle(x7,x1,0x12);
  x6 = Sse.Multiply(x6,x7);
  s40 = x6;
  x6 = Sse.Shuffle(x3,x5,4);
  x7 = Sse.Shuffle(x3,x6,0x93);
  s60 = x7;
  x7 = Sse.Shuffle(x4,x5,0xa4);
  x5 = Sse.Shuffle(x4,x7,0x93);
  s10 = x5;
  x5 = Sse.Shuffle(sa0,sa0,0x9e);
  x5 = Sse.Multiply(x5,s60);
  s20 = x5;
  x5 = Sse.Subtract(s30,s20);
  s30 = x5;
  s00 = x7;
  x7 = Sse.Shuffle(x3,x6,0x26);
  x6 = Sse.Shuffle(x2,x2,0x9e);
  x6 = Sse.Multiply(x6,s10);
  x5 = Sse.Shuffle(x0,x0,0x7b);
  x5 = Sse.Multiply(x5,x7);
  x7 = Sse.Subtract(s70,x5);
  x5 = Sse.Subtract(s50,x6);
  s50 = x5;
  x6 = Sse.Shuffle(x4,s00,0x26);
  x5 = Sse.Shuffle(x1,x1,0x7b);
  x6 = Sse.Multiply(x6,x5);
  x5 = Sse.Subtract(s40,x6);
  x6 = s80;
  s40 = x5;
  x5 = x3;
  x3 = Sse.Shuffle(x3,x6,0x4c);
  x5 = Sse.Shuffle(x5,x6,0x4a);
  s20 = x3;
  x3 = x4;
  x4 = Sse.Shuffle(x4,x6,0xec);
  x3 = Sse.Shuffle(x3,x6,0xea);
  x6 = sa0;
  s10 = x3;
  x3 = s20;
  s00 = x4;
  x5 = Sse.Shuffle(x5,x5,0x2c);
  x6 = Sse.Shuffle(x6,x6,0x33);
  x6 = Sse.Multiply(x6,x5);
  x5 = s10;
  x2 = Sse.Shuffle(x2,x2,0x33);
  x3 = Sse.Shuffle(x3,x3,0x93);
  x5 = Sse.Shuffle(x5,x5,0x2c);
  x5 = Sse.Multiply(x5,x2);
  x2 = s00;
  x1 = Sse.Shuffle(x1,x1,0x8d);
  x4 = Sse.Shuffle(x0,x0,0x8d);
  x3 = Sse.Multiply(x3,x4);
  x4 = s30;
  x2 = Sse.Shuffle(x2,x2,0x93);
  x2 = Sse.Multiply(x2,x1);
  x1 = x4;
  x4 = Sse.Subtract(x4,x6);
  x1 = Sse.Add(x1,x6);
  x6 = s50;
  x1 = Sse.Shuffle(x1,x4,0xd8);
  x4 = Sse.Subtract(x7,x3);
  x7 = Sse.Add(x7,x3);
  x3 = x6;
  x4 = Sse.Shuffle(x4,x7,0xd8);
  x3 = Sse.Add(x3,x5);
  x6 = Sse.Subtract(x6,x5);
  x3 = Sse.Shuffle(x3,x6,0xd8);
  x6 = s40;
  x1 = Sse.Shuffle(x1,x1,0xd8);
  x5 = Sse.Subtract(x6,x2);
  x6 = Sse.Add(x6,x2);
  x2 = x1;
  x1 = Sse.Multiply(x1,x0);
  x0 = Sse.Shuffle(x0,x1,0x40);
  x0 = Sse.Add(x0,x1);
  x1 = Sse.Shuffle(x1,x0,0x30);
  x1 = Sse.Add(x1,x0);
  x0 = Vector128.Create(1.0f);
  x1 = Sse.Shuffle(x1,x1,0xaa);
  x0 = Sse.Divide(x0,x1);
  x5 = Sse.Shuffle(x5,x6,0xd8);
  
  x1 = x0;
  x4 = Sse.Shuffle(x4,x4,0xd8);
  x3 = Sse.Shuffle(x3,x3,0xd8);
  x5 = Sse.Shuffle(x5,x5,0xd8);
  x1 = Sse.Multiply(x1,x2);
  x4 = Sse.Multiply(x4,x0);
  x3 = Sse.Multiply(x3,x0);
  x5 = Sse.Multiply(x5,x0);
  Write(output, 0 * 4, x1);
  Write(output, 1 * 4, x4);
  Write(output, 2 * 4, x3);
  Write(output, 3 * 4, x5);
    }
    static Vector128<float> Read(ReadOnlySpan<float> input, int offset) => Vector128.Create(input[offset], input[offset + 1], input[offset + 2], input[offset + 3]);
    static void Write(Span<float> output, int offset, Vector128<float> value)
    {
        for (int i = 0; i < 4; ++i) output[offset + i] = value.GetElement(i);
    }
}
