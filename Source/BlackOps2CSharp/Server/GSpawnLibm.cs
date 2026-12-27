namespace T6.Game;

// ============================================================================
// __libm_sse2_cosf (t6mp 00a74613; LIBCMT _cosf_sse2_.obj): the statically linked CRT's single-precision cosine as
// SetPointsBaseWeight (006d00e0) calls it for the cone threshold. The fast path (|x| < 8192) is a 64-entry sin / cos
// table (00cdbcc0) plus a Taylor correction in double precision; its constants are read from the image
// (00cdc0c0..00cdc110). |x| below 2^-? (the exponent test wraps) is 1 - x * x; Inf / NaN is x - x (NaN); the
// remaining large arguments take retail's x87 path (00a80420), which the port does not reproduce: a loud trap.
// `Tools/spawn_oracle.py` compares this function against t6mp's own over a float sweep.
// ============================================================================

internal static class SpawnLibm
{
    // 00cdbcc0: 64 x { sin(k * pi / 32), cos(k * pi / 32) } as doubles
    static readonly ulong[] s_table =
    [
        0x0000000000000000UL, 0x3ff0000000000000UL, 0x3fb917a6bc29b42cUL, 0x3fefd88da3d12526UL,
        0x3fc8f8b83c69a60bUL, 0x3fef6297cff75cb0UL, 0x3fd294062ed59f06UL, 0x3fee9f4156c62ddaUL,
        0x3fd87de2a6aea963UL, 0x3fed906bcf328d46UL, 0x3fde2b5d3806f63bUL, 0x3fec38b2f180bdb1UL,
        0x3fe1c73b39ae68c8UL, 0x3fea9b66290ea1a3UL, 0x3fe44cf325091dd6UL, 0x3fe8bc806b151741UL,
        0x3fe6a09e667f3bcdUL, 0x3fe6a09e667f3bcdUL, 0x3fe8bc806b151741UL, 0x3fe44cf325091dd6UL,
        0x3fea9b66290ea1a3UL, 0x3fe1c73b39ae68c8UL, 0x3fec38b2f180bdb1UL, 0x3fde2b5d3806f63bUL,
        0x3fed906bcf328d46UL, 0x3fd87de2a6aea963UL, 0x3fee9f4156c62ddaUL, 0x3fd294062ed59f06UL,
        0x3fef6297cff75cb0UL, 0x3fc8f8b83c69a60bUL, 0x3fefd88da3d12526UL, 0x3fb917a6bc29b42cUL,
        0x3ff0000000000000UL, 0x0000000000000000UL, 0x3fefd88da3d12526UL, 0xbfb917a6bc29b42cUL,
        0x3fef6297cff75cb0UL, 0xbfc8f8b83c69a60bUL, 0x3fee9f4156c62ddaUL, 0xbfd294062ed59f06UL,
        0x3fed906bcf328d46UL, 0xbfd87de2a6aea963UL, 0x3fec38b2f180bdb1UL, 0xbfde2b5d3806f63bUL,
        0x3fea9b66290ea1a3UL, 0xbfe1c73b39ae68c8UL, 0x3fe8bc806b151741UL, 0xbfe44cf325091dd6UL,
        0x3fe6a09e667f3bcdUL, 0xbfe6a09e667f3bcdUL, 0x3fe44cf325091dd6UL, 0xbfe8bc806b151741UL,
        0x3fe1c73b39ae68c8UL, 0xbfea9b66290ea1a3UL, 0x3fde2b5d3806f63bUL, 0xbfec38b2f180bdb1UL,
        0x3fd87de2a6aea963UL, 0xbfed906bcf328d46UL, 0x3fd294062ed59f06UL, 0xbfee9f4156c62ddaUL,
        0x3fc8f8b83c69a60bUL, 0xbfef6297cff75cb0UL, 0x3fb917a6bc29b42cUL, 0xbfefd88da3d12526UL,
        0x0000000000000000UL, 0xbff0000000000000UL, 0xbfb917a6bc29b42cUL, 0xbfefd88da3d12526UL,
        0xbfc8f8b83c69a60bUL, 0xbfef6297cff75cb0UL, 0xbfd294062ed59f06UL, 0xbfee9f4156c62ddaUL,
        0xbfd87de2a6aea963UL, 0xbfed906bcf328d46UL, 0xbfde2b5d3806f63bUL, 0xbfec38b2f180bdb1UL,
        0xbfe1c73b39ae68c8UL, 0xbfea9b66290ea1a3UL, 0xbfe44cf325091dd6UL, 0xbfe8bc806b151741UL,
        0xbfe6a09e667f3bcdUL, 0xbfe6a09e667f3bcdUL, 0xbfe8bc806b151741UL, 0xbfe44cf325091dd6UL,
        0xbfea9b66290ea1a3UL, 0xbfe1c73b39ae68c8UL, 0xbfec38b2f180bdb1UL, 0xbfde2b5d3806f63bUL,
        0xbfed906bcf328d46UL, 0xbfd87de2a6aea963UL, 0xbfee9f4156c62ddaUL, 0xbfd294062ed59f06UL,
        0xbfef6297cff75cb0UL, 0xbfc8f8b83c69a60bUL, 0xbfefd88da3d12526UL, 0xbfb917a6bc29b42cUL,
        0xbff0000000000000UL, 0x0000000000000000UL, 0xbfefd88da3d12526UL, 0x3fb917a6bc29b42cUL,
        0xbfef6297cff75cb0UL, 0x3fc8f8b83c69a60bUL, 0xbfee9f4156c62ddaUL, 0x3fd294062ed59f06UL,
        0xbfed906bcf328d46UL, 0x3fd87de2a6aea963UL, 0xbfec38b2f180bdb1UL, 0x3fde2b5d3806f63bUL,
        0xbfea9b66290ea1a3UL, 0x3fe1c73b39ae68c8UL, 0xbfe8bc806b151741UL, 0x3fe44cf325091dd6UL,
        0xbfe6a09e667f3bcdUL, 0x3fe6a09e667f3bcdUL, 0xbfe44cf325091dd6UL, 0x3fe8bc806b151741UL,
        0xbfe1c73b39ae68c8UL, 0x3fea9b66290ea1a3UL, 0xbfde2b5d3806f63bUL, 0x3fec38b2f180bdb1UL,
        0xbfd87de2a6aea963UL, 0x3fed906bcf328d46UL, 0xbfd294062ed59f06UL, 0x3fee9f4156c62ddaUL,
        0xbfc8f8b83c69a60bUL, 0x3fef6297cff75cb0UL, 0xbfb917a6bc29b42cUL, 0x3fefd88da3d12526UL,
    ];

    const uint K_SCALE = 0x4122f983;   // 00cdc108: 64 / (2 pi) as a float (10.185916)
    const float K_ROUND = 12582912.0f; // 00cdc110: 1.5 * 2^23
    const ulong C1 = 0x77b921fb54444000UL;   // 00cdc0d8
    const ulong C2 = 0x7532e7b9676733afUL;   // 00cdc0d0
    const double HALF = -0.5, SIXTH = -0.16666666666666666, FOURTH24 = 0.041666666666666664, F120 = 0.008333333333333333;

    // ===== t6mp 00a74613: __libm_sse2_cosf =====
    public static float cosf(float x)
    {
        uint xb = BitConverter.SingleToUInt32Bits(x);
        ushort ax = (ushort)(((xb >> 16) & 0x7fff) - 0x80);           // pextrw / and 0x7fff / sub ax, 0x80
        if (ax > 0x457f)                                                // cmp ax, 0x457f / ja
        {
            if ((short)ax <= 0x457f)                                    // jg 00a7472e
            {
                double d = x;                                           // tiny: cos x = 1 - x * x
                d *= d;
                return (float)(1.0 - d);
            }
            if ((xb & 0x7f800000) == 0x7f800000)
                return x - x;                                           // Inf: NaN; NaN: NaN
            throw new T6GameTrap(0x00a74613, "__libm_sse2_cosf of |x| >= 8192 takes retail's x87 path (00a80420), which is not ported");
        }

        float t = BitConverter.UInt32BitsToSingle(K_SCALE) * x;                          // mulss xmm1, xmm0
        int k0 = (int)Math.Round(t, MidpointRounding.ToEven);                            // cvtss2si edx, xmm1
        ulong sign = xb & 0x80000000u;                                                   // andpd xmm3, xmm0 (mask 0x80000000)
        double xd = x;                                                                   // cvtss2sd
        float tr = (t + K_ROUND) - K_ROUND;                                              // addss / subss 00cdc110
        ulong s3 = (sign << 32) ^ (sign << 29);                                          // psllq 0x20 ^ psllq 0x1d
        int idx = (k0 + 0x1c7610) & 0x3f;
        double k1 = BitConverter.UInt64BitsToDouble(C1 ^ s3);                            // xorpd xmm2, xmm3
        double k2 = BitConverter.UInt64BitsToDouble(C2 ^ s3);                            // xorpd xmm3, 00cdc0d0
        double kd = BitConverter.UInt64BitsToDouble((ulong)BitConverter.SingleToUInt32Bits(tr) << 29);   // psllq xmm1, 0x1d
        double p1 = k1 * kd;                                                             // mulsd xmm2, xmm1
        double p2 = k2 * kd;                                                             // mulsd xmm3, xmm1
        double r = xd - p1;                                                              // subsd xmm0, xmm2
        double rc = p2 + r;                                                              // addsd xmm3, xmm0
        double z = r * r;                                                                // mulsd xmm0, xmm0
        double cosPoly = HALF * z;                                                       // xmm4
        double sinPoly = SIXTH * z;                                                      // xmm5
        double z2 = z * z;
        cosPoly += 1.0;
        double c24 = FOURTH24 * z2;                                                      // xmm6
        sinPoly += 1.0;
        double c120 = F120 * z2;                                                         // xmm7
        cosPoly += c24;
        sinPoly += c120;
        double tabSin = BitConverter.UInt64BitsToDouble(s_table[idx * 2]);
        double tabCos = BitConverter.UInt64BitsToDouble(s_table[idx * 2 + 1]);
        double a = tabSin;                                                               // movsd xmm2, [eax]
        double b = rc * tabCos;                                                          // mulsd xmm3, [eax + 8]
        a *= cosPoly;
        b *= sinPoly;
        return (float)(a + b);                                                           // addsd / cvtsd2ss
    }

    // ===== t6mp 00a742b4: __libm_sse2_sinf =====
    // The same reduction, table (00cdb860 holds the values of 00cdbcc0) and polynomials as the cosine; the table index
    // starts a quarter turn earlier (0x1c7600). A tiny |x| is x * (1 - 2^-30) (00cdbca8); Inf / NaN is x - x; the
    // remaining large arguments take retail's x87 path (00a80550): a loud trap. VEH_UpdateBody (00860270) calls it for
    // the jolt wave.
    public static float sinf(float x)
    {
        uint xb = BitConverter.SingleToUInt32Bits(x);
        ushort ax = (ushort)(((xb >> 16) & 0x7fff) - 0x80);
        if (ax > 0x457f)
        {
            if ((short)ax <= 0x457f)                                    // jg 00a743c7
                return (float)((double)x * BitConverter.UInt64BitsToDouble(0x3fefffffff800000UL));   // 00a743ba: mulsd 00cdbca8
            if ((xb & 0x7f800000) == 0x7f800000)
                return x - x;
            throw new T6GameTrap(0x00a742b4, "__libm_sse2_sinf of |x| >= 8192 takes retail's x87 path (00a80550), which is not ported");
        }

        float t = BitConverter.UInt32BitsToSingle(K_SCALE) * x;
        int k0 = (int)Math.Round(t, MidpointRounding.ToEven);
        ulong sign = xb & 0x80000000u;
        double xd = x;
        float tr = (t + K_ROUND) - K_ROUND;
        ulong s3 = (sign << 32) ^ (sign << 29);
        int idx = (k0 + 0x1c7600) & 0x3f;                                                // 00a7430d
        double k1 = BitConverter.UInt64BitsToDouble(C1 ^ s3);
        double k2 = BitConverter.UInt64BitsToDouble(C2 ^ s3);
        double kd = BitConverter.UInt64BitsToDouble((ulong)BitConverter.SingleToUInt32Bits(tr) << 29);
        double p1 = k1 * kd;
        double p2 = k2 * kd;
        double r = xd - p1;
        double rc = p2 + r;
        double z = r * r;
        double cosPoly = HALF * z;
        double sinPoly = SIXTH * z;
        double z2 = z * z;
        cosPoly += 1.0;
        double c24 = FOURTH24 * z2;
        sinPoly += 1.0;
        double c120 = F120 * z2;
        cosPoly += c24;
        sinPoly += c120;
        double a = BitConverter.UInt64BitsToDouble(s_table[idx * 2]);
        double b = rc * BitConverter.UInt64BitsToDouble(s_table[idx * 2 + 1]);
        a *= cosPoly;
        b *= sinPoly;
        return (float)(a + b);
    }
}
