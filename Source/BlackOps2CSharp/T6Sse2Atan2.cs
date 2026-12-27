using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace T6.Game;

/// <summary>
/// LIBCMT <c>__libm_sse2_atan2</c> (server 0x00a3495d), the CRT routine retail calls directly from
/// gjk_polygon_cylinder_t::support (0x0073bc0a). Transcribed instruction by instruction over the XMM
/// register lanes it uses; its constant block (0x00b8afb0..0x00b8bb68) is copied from the server image.
/// The reduction's reciprocal estimate is the hardware <c>rcpss</c>, as in retail.
/// </summary>
internal static class T6Sse2Atan2
{
    // Server image 0x00b8afb0 .. 0x00b8bb68 (375 qwords).
    static readonly ulong[] Table =
    [
        0x3F9DFDCDCA1CBE00UL, 0x3CBBF1AF541BEEEBUL, 0x3F9EFD93B1FA8F00UL, 0x3CAEC28B7C82240FUL,
        0x3F9FFD55BBA97600UL, 0x3CA2542779D776DEUL, 0x3FA0FE66DA9B9480UL, 0x3CCB774D8C4158A7UL,
        0x3FA1FE1A5C2EC480UL, 0x3CA76218247A3F13UL, 0x3FA2FDC4E3737D80UL, 0x3CC72E1A1BC72F46UL,
        0x3FA3FD65F169C980UL, 0x3CC645C8C29C5918UL, 0x3FA4FCFD072DFF00UL, 0x3CCE56D85BEC38D0UL,
        0x3FA5FC89A5FA3B00UL, 0x3CB6A576E77E9CFFUL, 0x3FA6FC0B4F27D580UL, 0x3CBD84466AC1FA70UL,
        0x3FA7FB818430DA00UL, 0x3CB4FCF220E10D62UL, 0x3FA8FAEBC6B17A80UL, 0x3CBD35BE8E7991AFUL,
        0x3FA9FA4998698480UL, 0x3CC7D322907AF0ACUL, 0x3FAAF99A7B3DD400UL, 0x3CB7B4EADFF556F1UL,
        0x3FABF8DDF139C400UL, 0x3CC0E7601CB4D580UL, 0x3FACF8137C90A100UL, 0x3CCDDE0567596F06UL,
        0x3FADF73A9F9F1880UL, 0x3C6F6D7251DF7A1AUL, 0x3FAEF652DCECA480UL, 0x3CC6FAC53BA41C56UL,
        0x3FAFF55BB72CFD80UL, 0x3CCA71B6593C96E0UL, 0x3FB0F99EA71D5280UL, 0x3CC37B7E58044F28UL,
        0x3FB1F86DBF082D40UL, 0x3CB8DED447119A21UL, 0x3FB2F719318A4A80UL, 0x3CBA027FA2EF3730UL,
        0x3FB3F59F0E7C5580UL, 0x3CBD6B1338A177E1UL, 0x3FB4F3FD677292C0UL, 0x3CCD9008D3626498UL,
        0x3FB5F2324FD2D780UL, 0x3CC93151B4880263UL, 0x3FB6F03BDCEA4B00UL, 0x3CA9D81FE35DA0BDUL,
        0x3FB7EE182602F100UL, 0x3CAD1824D59F9E13UL, 0x3FB8EBC54478FB00UL, 0x3CC41732880CAD25UL,
        0x3FB9E94153CFDCC0UL, 0x3CC8B4665C3AD389UL, 0x3FBAE68A71C72280UL, 0x3CCC1C014E6910BAUL,
        0x3FBBE39EBE6F07C0UL, 0x3C8BEF71E5340B31UL, 0x3FBCE07C5C3CCA00UL, 0x3CC91138E6425919UL,
        0x3FBDDD21701EBA40UL, 0x3CC7329DFF9AEDFCUL, 0x3FBED98C21900400UL, 0x3CCD7B1699E9B4E1UL,
        0x3FBFD5BA9AAC2F40UL, 0x3CC6E32C897989F4UL, 0x3FC0E6ADCCF40880UL, 0x3C88A39739119CBDUL,
        0x3FC1E1FAFB043720UL, 0x3CAB92DE9BAC94C2UL, 0x3FC2DCBDB2FBA1E0UL, 0x3CCF31E50E0AAC2AUL,
        0x3FC3D6EEE8C66260UL, 0x3CB8B0D1D8674941UL, 0x3FC4D087A9DA4F00UL, 0x3CC747CC8FC6B7C6UL,
        0x3FC5C9811E3EC260UL, 0x3CB3BEAD534FFBC3UL, 0x3FC6C1D4898933C0UL, 0x3CC8DAD56B13F878UL,
        0x3FC7B97B4BCE5B00UL, 0x3C91347B0B4F881DUL, 0x3FC8B06EE2879C20UL, 0x3CB17739967E7B9EUL,
        0x3FC9A6A8E96C8620UL, 0x3CA873D8079ED0D2UL, 0x3FCA9C231B403260UL, 0x3CC943A2EFA2732AUL,
        0x3FCB90D7529260A0UL, 0x3C9022F621A5C1CBUL, 0x3FCC84BF8A742E60UL, 0x3CBB9A908BE5F457UL,
        0x3FCD77D5DF205720UL, 0x3CC671923454D166UL, 0x3FCE6A148E96EC40UL, 0x3CBAC33591014FBBUL,
        0x3FCF5B75F92C80C0UL, 0x3CCD62ADB8F3DEBFUL, 0x3FD09DC597D86360UL, 0x3CA2C5C8E721970DUL,
        0x3FD18BF5A30BF170UL, 0x3CC04C3291D22C70UL, 0x3FD278372057EF40UL, 0x3CB6F88322C92038UL,
        0x3FD362773707EBC0UL, 0x3CC79A716AED2634UL, 0x3FD44AA436C2AF00UL, 0x3CC35150DE1D5262UL,
        0x3FD530AD9951CD40UL, 0x3CC3B6A66DFDDEFEUL, 0x3FD614840309CFE0UL, 0x3C99636A3AA3B840UL,
        0x3FD6F61941E4DEF0UL, 0x3C81CE2A8C848B74UL, 0x3FD7D5604B63B3F0UL, 0x3CBD69C885C2B24AUL,
        0x3FD8B24D394A1B20UL, 0x3CB5B6D0BA3748FBUL, 0x3FD98CD5454D6B10UL, 0x3CC0CF364C47E854UL,
        0x3FDA64EEC3CC23F0UL, 0x3CC96D909F257A40UL, 0x3FDB3A911DA65C60UL, 0x3CC8D70C3D8E5282UL,
        0x3FDC0DB4C94EC9E0UL, 0x3CCF19F18C7B659EUL, 0x3FDCDE53432C1350UL, 0x3C82E982DDF3872AUL,
        0x3FDDAC670561BB40UL, 0x3CCED15BF9117B2FUL, 0x3FDF40DD0B541410UL, 0x3CBF2E33691E3EAFUL,
        0x3FE0657E94DB30C8UL, 0x3CCF1525B504E5B1UL, 0x3FE1255D9BFBD2A8UL, 0x3C9ED42511E3F11DUL,
        0x3FE1E00BABDEFEB0UL, 0x3CBF9B5C835E1666UL, 0x3FE2958E59308E30UL, 0x3C9BD86313CE4FDEUL,
        0x3FE345F01CCE37B8UL, 0x3CBA204226F8E220UL, 0x3FE3F13FB89E96F0UL, 0x3CC0F67C5A493228UL,
        0x3FE4978FA3269EE0UL, 0x3CA2483350FE548BUL, 0x3FE538F57B890618UL, 0x3CCAE448B5425ADFUL,
        0x3FE5D58987169B18UL, 0x3C60028E4BC5E7CAUL, 0x3FE66D663923E080UL, 0x3CCB48AC80A0BA22UL,
        0x3FE700A7C5784630UL, 0x3CBE73CB2DA55211UL, 0x3FE78F6BBD5D3158UL, 0x3CC9406A08980374UL,
        0x3FE819D0B7158A48UL, 0x3CC32044EEB16238UL, 0x3FE89FF5FF57F1F0UL, 0x3CCEAA465A1E885EUL,
        0x3FE921FB54442D18UL, 0x3C81A62633145C07UL, 0x3FEA1A25F2C82500UL, 0x3CC79D2CF27BB9F4UL,
        0x3FEB034F38649C80UL, 0x3CCE4177296C907DUL, 0x3FEBDE70ED439FE0UL, 0x3CCB2EA54E469FD0UL,
        0x3FECAC7C57846F98UL, 0x3CC90DAE13AD18A7UL, 0x3FED6E57CF4F0AC8UL, 0x3CAA2711AEA54664UL,
        0x3FEE24DD44C855D0UL, 0x3CA7DEB184AACCF6UL, 0x3FEED0D97C9041C8UL, 0x3C9ED9D61C4A25B7UL,
        0x3FEF730BD281F698UL, 0x3CB9007887AF0CBCUL, 0x3FF006132E34D614UL, 0x3CCB6687BF50D1B2UL,
        0x3FF04E67277A01D4UL, 0x3CC85C45525B04FBUL, 0x3FF092CE471853CCUL, 0x3C8269F9B3E200C2UL,
        0x3FF0D38F2C5BA09CUL, 0x3CC485E47B9C8052UL, 0x3FF110EB007F39F4UL, 0x3CC5DA9A00F43560UL,
        0x3FF14B1DD5F90CE0UL, 0x3CADBDA551EB380CUL, 0x3FF1825F074030D8UL, 0x3CAF356E07A87962UL,
        0x3FF1B6E192EBBE44UL, 0x3C9B1B466A88828EUL, 0x3FF21862F3FADE34UL, 0x3CC2910EC51AD0E9UL,
        0x3FF270EF55A53A24UL, 0x3CA2CCA728503D82UL, 0x3FF2C1A241D66DC0UL, 0x3CCB0565AB16D51DUL,
        0x3FF30B6D796A4DA8UL, 0x3C96254CB03BB199UL, 0x3FF34F1FBB19EB08UL, 0x3CB301AF3699EC3BUL,
        0x3FF38D6A6CE13350UL, 0x3CC6ED3881757F0AUL, 0x3FF3C6E650B38044UL, 0x3CCAD6C766B1CE8EUL,
        0x3FF3FC176B7A855CUL, 0x3CCFEBBE5C42C0EFUL, 0x3FF42D70411F9EC0UL, 0x3CB25611B6FE2113UL,
        0x3FF45B54837351A0UL, 0x3C79E4A72EEDACC4UL, 0x3FF4861B4CFBE70CUL, 0x3CCFAA60B0B69B35UL,
        0x3FF4AE10FC6589A4UL, 0x3CA627E0BAEC0556UL, 0x3FF4D378C1999A0CUL, 0x3CAE37A859C6ABE3UL,
        0x3FF4F68DEA672614UL, 0x3CCB269F3E560042UL, 0x3FF51784FA1544B8UL, 0x3CBB72470DEA0FFAUL,
        0x3FF5368C951E9CFCUL, 0x3CA3485C35BAB308UL, 0x3FF56F6F33A3E6A4UL, 0x3CC710489148709EUL,
        0x3FF5A25052114E60UL, 0x3C78C2D0C89DE218UL, 0x3FF5D013C41ADABCUL, 0x3CB7E0AEE8653757UL,
        0x3FF5F97315254854UL, 0x3CC6CEEAE5BC4AE4UL, 0x3FF61F06C6A92B88UL, 0x3CAADE0ABD0C5397UL,
        0x3FF6414D44094C78UL, 0x3CCC7413EB34718DUL, 0x3FF660B02C736A04UL, 0x3CBE5349504CCD5FUL,
        0x3FF67D8863BC99BCUL, 0x3CA3242168F0B9B2UL, 0x3FF698213A9D5050UL, 0x3CC48CF8DEF5CEC4UL,
        0x3FF6B0BAE830C06CUL, 0x3CCD05CA8FA0091FUL, 0x3FF6C78C7EDEB194UL, 0x3CB648E6B5883FF8UL,
        0x3FF6DCC57BB565FCUL, 0x3CA6B1BCDDC36B8DUL, 0x3FF6F08F07435FE8UL, 0x3CCE6A858E8F20FFUL,
        0x3FF7030CF9403194UL, 0x3CC71A0F3B4EEF50UL, 0x3FF7145EAC2088A0UL, 0x3CCC04B50D099ABFUL,
        0x3FF7249FAA996A20UL, 0x3CB6A33079D2031AUL, 0x3FF7424DE90454D0UL, 0x3CCD8B145CFA3CB4UL,
        0x3FF75CBAD2A40BD4UL, 0x3CB482F22BCD7135UL, 0x3FF77467E364F600UL, 0x3CA2012DD8656424UL,
        0x3FF789BD2C160050UL, 0x3CCC1755F866A5B5UL, 0x3FF79D0F3FAD1C90UL, 0x3CC138727DC4FB7DUL,
        0x3FF7AEA38C1ACBD0UL, 0x3CB6207522B9B7A4UL, 0x3FF7BEB396C56998UL, 0x3CBD846D2C703B93UL,
        0x3FF7CD6F6DC59DB4UL, 0x3C969C1FED612CFCUL, 0x3FF7DAFF85A63058UL, 0x3C91EE9BCCA84EB2UL,
        0x3FF7E7862AA01578UL, 0x3CCD4E6C15369FAEUL, 0x3FF7F320A0F9F584UL, 0x3CC89C6DD9049B28UL,
        0x3FF7FDE80870C29CUL, 0x3CCFF7FB944F9B3BUL, 0x3FF807F2112987C4UL, 0x3CCA2F1C8E9D918DUL,
        0x3FF811518CDE39A4UL, 0x3CC05447FA03EEC9UL, 0x3FF81A16E43F1908UL, 0x3CC4329F1998F8A6UL,
        0x3FF82250768AC528UL, 0x3CAF0C39B497D282UL, 0x3FF831516233F560UL, 0x3CA436C0009D0312UL,
        0x3FF83EA8EDB40F70UL, 0x3CC3574074ADFB81UL, 0x3FF84A99FE251868UL, 0x3CCA92990C33A178UL,
        0x3FF8555A2787981CUL, 0x3CC89784728BB18AUL, 0x3FF85F14D43D81BCUL, 0x3CC037F0EE14ED60UL,
        0x3FF867ED918AB138UL, 0x3C7CA07933F18E43UL, 0x3FF87001C35928D0UL, 0x3CCC968AF3EA4B1BUL,
        0x3FF87769EB8E9568UL, 0x3CC85BDDFEE6EBAEUL, 0x3FF87E3AA32878ACUL, 0x3CB993C70F110E4CUL,
        0x3FF884855A158B24UL, 0x3CB54D73B9F2246FUL, 0x3FF88A58EC949D14UL, 0x3C9B07443DD06AD8UL,
        0x3FF88FC218ACE9D8UL, 0x3CCBFC41F4FC3D28UL, 0x3FF894CBDB6BEDF8UL, 0x3CCFF00257350652UL,
        0x3FF8997FBB8B19C0UL, 0x3C97652F3D7700A3UL, 0x3FF89DE605ACDBB0UL, 0x3CC43AA751E2A7F8UL,
        0x3FF8A205FD55873CUL, 0x3CCD9FBAE7ECADCAUL, 0x3FF921FB54442D18UL, 0x3C91A62633145C07UL,
        0x3FF921FB54442D18UL, 0x3C91A62633145C07UL, 0x400921FB54442D18UL, 0x3CA1A62633145C07UL,
        0x3FE921FB54442D18UL, 0x3C81A62633145C07UL, 0x8000000000000000UL, 0x8000000000000000UL,
        0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL,
        0x400921FB54442D18UL, 0x3CA1A62633145C07UL, 0xC00921FB54442D18UL, 0xBCA1A62633145C07UL,
        0x0000000000000000UL, 0x0000000000000000UL, 0x8000000000000000UL, 0x8000000000000000UL,
        0x8000000000000000UL, 0x8000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL,
        0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL,
        0x3CA1A62633145C07UL, 0x400921FB54442D18UL, 0xBCA1A62633145C07UL, 0xC00921FB54442D18UL,
        0x0000000000000000UL, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000000UL, 0xFFFFFFFFFFFFFFFFUL,
        0xFFFFFFFFFFFFFFFFUL, 0x0000000000000000UL, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000000UL,
        0x3FBC638F779524C9UL, 0xBFC4BEB38C93153FUL, 0x3FC62D29E534FA10UL, 0x4000742DA8A97A2DUL,
        0x800FFFFFFFFFFFFFUL, 0x4360000000000000UL, 0x3FF0000000000000UL,
    ];

    const int TableBase = 0xb8afb0;

    struct X
    {
        public ulong Lo, Hi;
        public X(ulong lo, ulong hi) { Lo = lo; Hi = hi; }
    }

    static X Load(int address) => new(Table[(address - TableBase) / 8], Table[(address - TableBase) / 8 + 1]);
    static ulong LoadQ(int address) => Table[(address - TableBase) / 8];
    static double D(ulong bits) => BitConverter.UInt64BitsToDouble(bits);
    static ulong B(double value) => BitConverter.DoubleToUInt64Bits(value);
    static int Pextrw(ulong lane, int word) => (int)((lane >> (16 * word)) & 0xffff);
    static ulong Pinsrw(ulong lane, int word, int value) =>
        (lane & ~(0xffffUL << (16 * word))) | ((ulong)(ushort)value << (16 * word));
    static ulong Paddw(ulong a, ulong b)
    {
        ulong r = 0;
        for (int w = 0; w < 4; ++w)
            r |= (ulong)(ushort)(Pextrw(a, w) + Pextrw(b, w)) << (16 * w);
        return r;
    }
    static ulong Paddd(ulong a, ulong b) =>
        (ulong)((uint)a + (uint)b) | ((ulong)((uint)(a >> 32) + (uint)(b >> 32)) << 32);

    /// <summary>The retail hardware estimate on SSE hosts; other hosts use the emulator's rounded reciprocal.</summary>
    static float Rcpss(float value) => ExactReciprocalForEmulatorComparison ? 1f / value :
        Sse.IsSupported ? Sse.ReciprocalScalar(Vector128.CreateScalar(value)).ToScalar()
            : 1f / value;

    /// <summary>
    /// Differential tests against the unicorn-emulated server image set this: the emulator's rcpss is the
    /// correctly rounded reciprocal, not the CPU estimate.
    /// </summary>
    internal static bool ExactReciprocalForEmulatorComparison;

    internal static double Atan2(double y, double x)
    {
        X xmm0 = new(B(y), 0), xmm1 = new(B(x), 0), xmm2, xmm3 = default, xmm4 = default, xmm5, xmm6, xmm7 = default;
        ulong savedY = xmm0.Lo, savedX = xmm1.Lo;
        int eax, ecx, edx;
        eax = Pextrw(xmm0.Lo, 3) & 0x7ff0;
        if ((uint)(eax - 0x3870) > 0xf00) goto Special;
        eax = Pextrw(xmm1.Lo, 3) & 0x7ff0;
        if ((uint)(eax - 0x3870) > 0xf00) goto Special;
    Main:
        xmm0 = new(xmm0.Lo, xmm1.Lo);                                    // unpcklpd xmm0, xmm1
        xmm5 = new(Pinsrw(0, 3, 0x800), 0);
        xmm5 = new(Paddw(xmm5.Lo, xmm1.Lo), Paddw(xmm5.Hi, xmm1.Hi));    // paddw xmm5, xmm1
        xmm5 = new(xmm5.Lo >> 0x1d, xmm5.Hi >> 0x1d);                     // psrlq xmm5, 0x1d
        // rcpss xmm3, xmm5 over a zeroed xmm3.
        xmm3 = new(BitConverter.SingleToUInt32Bits(Rcpss(BitConverter.UInt32BitsToSingle((uint)xmm5.Lo))), 0);
        xmm4 = new(Pinsrw(0, 3, 0x3800), 0);
        xmm3 = new(xmm3.Lo << 0x1d, xmm3.Hi << 0x1d);
        xmm3 = new(Paddw(xmm3.Lo, xmm4.Lo), Paddw(xmm3.Hi, xmm4.Hi));
        xmm3.Lo = B(D(xmm3.Lo) * D(xmm0.Lo));                             // mulsd xmm3, xmm0
        xmm2 = new(0, 0);
        xmm6 = new(Pinsrw(0, 2, 0x8000), 0);
        xmm7 = new(Pinsrw(0, 3, 0x7fff), 0);
        xmm3 = new(Paddd(xmm3.Lo, xmm6.Lo), Paddd(xmm3.Hi, xmm6.Hi));
        xmm3 = new(xmm3.Lo & xmm7.Lo, xmm3.Hi & xmm7.Hi);
        xmm5 = new(xmm3.Lo, xmm5.Hi);                                     // movsd xmm5, xmm3
        eax = Pextrw(xmm3.Lo, 3);
        xmm2 = new(Pinsrw(xmm2.Lo, 3, 0x4040), xmm2.Hi);
        xmm3.Lo = MinSd(xmm3.Lo, xmm2.Lo);
        edx = (int)((xmm0.Lo >> 63) | ((xmm0.Hi >> 63) << 1));            // movmskpd edx, xmm0
        xmm0 = new((xmm0.Lo << 1) >> 1, (xmm0.Hi << 1) >> 1);
        xmm5.Lo = D(xmm5.Lo) <= D(xmm2.Lo) ? ulong.MaxValue : 0;           // cmplesd xmm5, xmm2
        xmm1 = new((xmm1.Lo << 1) >> 1, (xmm1.Hi << 1) >> 1);
        xmm6 = new(xmm1.Lo, xmm6.Hi);
        xmm7 = new(xmm1.Lo, xmm7.Hi);
        xmm2 = new(xmm0.Lo, xmm2.Hi);
        xmm6.Lo = Pinsrw(xmm6.Lo, 0, 0);
        xmm7.Lo = B(D(xmm7.Lo) - D(xmm6.Lo));
        xmm4 = new(xmm0.Lo, xmm4.Hi);
        xmm6.Lo = B(D(xmm6.Lo) * D(xmm3.Lo));
        xmm4.Lo = B(D(xmm4.Lo) * D(xmm3.Lo));
        xmm7.Lo = B(D(xmm7.Lo) * D(xmm3.Lo));
        xmm0 = new(xmm0.Lo & xmm5.Lo, xmm0.Hi & xmm5.Hi);
        xmm0.Lo = B(D(xmm0.Lo) - D(xmm6.Lo));
        xmm1 = new(xmm1.Lo & xmm5.Lo, xmm1.Hi & xmm5.Hi);
        xmm4.Lo = B(D(xmm4.Lo) + D(xmm1.Lo));
        xmm0.Lo = B(D(xmm0.Lo) - D(xmm7.Lo));
        eax &= 0x7ff0;
        eax -= 0x3f9e;
        if ((uint)eax > 0x461) goto Large;
        xmm0.Lo = B(D(xmm0.Lo) / D(xmm4.Lo));
        ecx = Pextrw(xmm3.Lo, 3);
        xmm2 = new(LoadQ(0xb8bb30), xmm2.Hi);
        xmm3 = new(LoadQ(0xb8bb40), xmm3.Hi);
        eax = Pextrw(xmm5.Lo, 0);
        edx += edx;
        xmm6 = Load(edx * 8 + 0xb8ba30);
        xmm1 = Load(edx * 8 + 0xb8ba70);
        ecx -= 0x3f9e;
        eax = ~eax & 1;
        ecx += eax;
        ecx += ecx;
        xmm5 = Load(ecx * 8 + 0xb8afb0);
        xmm5 = new(xmm5.Lo ^ xmm1.Lo, xmm5.Hi ^ xmm1.Hi);
        xmm5 = new(B(D(xmm5.Lo) + D(xmm6.Lo)), B(D(xmm5.Hi) + D(xmm6.Hi)));
        xmm6 = new(xmm5.Lo, xmm6.Hi);
        xmm5 = new(xmm5.Hi, xmm5.Hi);
        xmm1 = new(xmm1.Lo ^ xmm0.Lo, xmm1.Hi ^ xmm0.Hi);
        xmm4 = new(xmm1.Lo, xmm4.Hi);
        xmm0.Lo = B(D(xmm0.Lo) * D(xmm0.Lo));
        xmm2.Lo = B(D(xmm2.Lo) * D(xmm0.Lo));
        xmm3.Lo = B(D(xmm3.Lo) + D(xmm0.Lo));
        xmm1.Lo = B(D(xmm1.Lo) + D(xmm6.Lo));
        xmm6.Lo = B(D(xmm6.Lo) - D(xmm1.Lo));
        xmm6.Lo = B(D(xmm6.Lo) + D(xmm4.Lo));
        xmm2.Lo = B(D(xmm2.Lo) + D(LoadQ(0xb8bb38)));
        xmm3.Lo = B(D(xmm3.Lo) * D(xmm0.Lo));
        xmm4.Lo = B(D(xmm4.Lo) * D(xmm0.Lo));
        xmm6.Lo = B(D(xmm6.Lo) + D(xmm5.Lo));
        xmm2.Lo = B(D(xmm2.Lo) * D(xmm4.Lo));
        xmm3.Lo = B(D(xmm3.Lo) + D(LoadQ(0xb8bb48)));
        xmm2.Lo = B(D(xmm2.Lo) * D(xmm3.Lo));
        xmm2.Lo = B(D(xmm2.Lo) + D(xmm6.Lo));
        xmm1.Lo = B(D(xmm1.Lo) + D(xmm2.Lo));
        return D(xmm1.Lo);
    Large:
        eax += 0x3ae;
        if ((uint)eax > 0x3ae) goto Extreme;
        xmm4 = new(Pinsrw(0, 3, 0x3ff0), 0);
        xmm4.Lo = B(D(xmm4.Lo) / D(xmm1.Lo));
        edx += edx;
        xmm6 = Load(edx * 8 + 0xb8ba70);
        xmm3 = new(xmm3.Lo, xmm3.Lo);                                     // unpcklpd xmm3, xmm3
        xmm0 = new(xmm0.Lo ^ xmm6.Lo, xmm0.Hi ^ xmm6.Hi);
        xmm2 = new(xmm2.Lo ^ xmm6.Lo, xmm2.Hi ^ xmm6.Hi);
        xmm3 = new(xmm3.Lo ^ xmm6.Lo, xmm3.Hi ^ xmm6.Hi);
        xmm7 = Load(edx * 8 + 0xb8bab0);
        xmm1 = new(LoadQ(0xb8bb30), xmm1.Hi);
        xmm5 = new(LoadQ(0xb8bb40), xmm5.Hi);
        {
            X mask = Load(edx * 8 + 0xb8baf0);
            xmm3 = new(xmm3.Lo & mask.Lo, xmm3.Hi & mask.Hi);
        }
        xmm2.Lo = B(D(xmm2.Lo) * D(xmm4.Lo));
        xmm0.Lo = B(D(xmm0.Lo) * D(xmm4.Lo));
        xmm6 = new(xmm2.Lo, xmm6.Hi);
        xmm2.Lo = B(D(xmm2.Lo) * D(xmm2.Lo));
        xmm1.Lo = B(D(xmm1.Lo) * D(xmm2.Lo));
        xmm5.Lo = B(D(xmm5.Lo) + D(xmm2.Lo));
        xmm6.Lo = B(D(xmm6.Lo) * D(xmm2.Lo));
        xmm1.Lo = B(D(xmm1.Lo) + D(LoadQ(0xb8bb38)));
        xmm5.Lo = B(D(xmm5.Lo) * D(xmm2.Lo));
        xmm7.Lo = B(D(xmm7.Lo) + D(xmm0.Lo));
        xmm7 = new(B(D(xmm7.Lo) + D(xmm3.Lo)), B(D(xmm7.Hi) + D(xmm3.Hi)));
        xmm1.Lo = B(D(xmm1.Lo) * D(xmm6.Lo));
        xmm5.Lo = B(D(xmm5.Lo) + D(LoadQ(0xb8bb48)));
        xmm5.Lo = B(D(xmm5.Lo) * D(xmm1.Lo));
        xmm5.Lo = B(D(xmm5.Lo) + D(xmm7.Lo));
        xmm7 = new(xmm7.Hi, xmm7.Hi);
        xmm5.Lo = B(D(xmm5.Lo) + D(xmm7.Lo));
        return D(xmm5.Lo);
    Extreme:
        // 0x00a34bee: the original operands.
        xmm1 = new(savedX, xmm1.Hi);
        xmm0 = new(savedY, xmm0.Hi);
        eax = Pextrw(xmm1.Lo, 3) & 0x7ff0;
        ecx = Pextrw(xmm0.Lo, 3) & 0x7ff0;
        if (ecx > eax)
        {
            xmm0.Lo &= 0x8000000000000000UL;
            xmm0.Lo ^= LoadQ(0xb8b9f0);
            return D(xmm0.Lo);
        }
        ecx = Pextrw(xmm1.Lo, 3);
        if (ecx > 0x7fff)
        {
            xmm0.Lo &= 0x8000000000000000UL;
            xmm0.Lo ^= LoadQ(0xb8ba00);
            return D(xmm0.Lo);
        }
        return D(xmm0.Lo) / D(xmm1.Lo);
    Special:
        // 0x00a34c58
        ecx = Pextrw(xmm0.Lo, 3) & 0x7ff0;
        eax = Pextrw(xmm1.Lo, 3) & 0x7ff0;
        if (ecx == 0x7ff0) goto YNotFinite;
        if (eax == 0x7ff0) goto XNotFinite;
        xmm3 = new(LoadQ(0xb8bb58), xmm3.Hi);
        edx = 0x400;
        xmm4 = new(LoadQ(0xb8bb50), xmm4.Hi);
        xmm6 = new(0, 0);
        xmm7 = new(LoadQ(0xb8bb60), xmm7.Hi);
        if (ecx == 0)
        {
            edx -= 0x370;
            xmm0.Lo = B(D(xmm0.Lo) * D(xmm3.Lo));
            ecx = Pextrw(xmm0.Lo, 3) & 0x7ff0;
            if (ecx == 0)
            {
                // 0x00a34e27: y is zero; pi (carrying y's sign) for negative x.
                if ((Pextrw(xmm1.Lo, 3) & 0x8000) != 0)
                    xmm0.Lo |= PairSum(0xb8ba00);
                return D(xmm0.Lo);
            }
        }
        if (eax == 0)
        {
            edx += 0x370;
            xmm1.Lo = B(D(xmm1.Lo) * D(xmm3.Lo));
            eax = Pextrw(xmm1.Lo, 3) & 0x7ff0;
            if (eax == 0)
            {
                // 0x00a34e50: x is zero; pi/2 with y's sign.
                xmm0.Lo = (xmm0.Lo >> 63) << 63;
                xmm0.Lo |= PairSum(0xb8b9f0);
                return D(xmm0.Lo);
            }
        }
        edx += ecx;
        edx -= eax;
        if ((uint)edx > 0x800) goto Extreme;
        edx += 0x3bf0;
        xmm6.Lo = Pinsrw(xmm6.Lo, 3, edx);
        xmm0 = new(xmm0.Lo & xmm4.Lo, xmm0.Hi & xmm4.Hi);
        xmm1 = new(xmm1.Lo & xmm4.Lo, xmm1.Hi & xmm4.Hi);
        xmm0 = new(xmm0.Lo | xmm6.Lo, xmm0.Hi | xmm6.Hi);
        xmm1 = new(xmm1.Lo | xmm7.Lo, xmm1.Hi | xmm7.Hi);
        goto Main;
    YNotFinite:
        {
            // 0x00a34d1e
            if ((((uint)(xmm0.Lo >> 32) & 0xfffff) | (uint)xmm0.Lo) != 0)
                return D(xmm0.Lo);                                         // y is a NaN
            xmm0.Lo = (xmm0.Lo >> 63) << 63;
            if (eax < 0x7ff0)
            {
                xmm0.Lo |= PairSum(0xb8b9f0);
                return D(xmm0.Lo);
            }
            // 0x00a34d66: x is infinite or a NaN too.
            uint xHigh = (uint)(xmm1.Lo >> 32);
            if (((xHigh & 0xfffff) | (uint)xmm1.Lo) != 0)
                return D(xmm1.Lo);
            if ((xHigh & 0x80000000) == 0)
            {
                xmm0.Lo |= PairSum(0xb8ba10);
                return D(xmm0.Lo);
            }
            // 0x00a34db1: addpd of the pi/4 and pi/2 pairs, then high + low.
            X quarter = Load(0xb8ba10), half = Load(0xb8b9f0);
            ulong lo = B(D(quarter.Lo) + D(half.Lo)), hi = B(D(quarter.Hi) + D(half.Hi));
            xmm0.Lo |= B(D(lo) + D(hi));
            return D(xmm0.Lo);
        }
    XNotFinite:
        {
            // 0x00a34dd6
            uint xHigh = (uint)(xmm1.Lo >> 32);
            if (((xHigh & 0xfffff) | (uint)xmm1.Lo) != 0)
                return D(xmm1.Lo);                                         // x is a NaN
            xmm0.Lo = (xmm0.Lo >> 63) << 63;
            if ((xHigh & 0x80000000) == 0)
                return D(xmm0.Lo);
            xmm0.Lo |= PairSum(0xb8ba00);
            return D(xmm0.Lo);
        }
    }

    // movapd xmm5, [pair]; pshufd xmm4, xmm5, 0xee; addsd xmm5, xmm4: low + high of a constant pair.
    static ulong PairSum(int address)
    {
        X pair = Load(address);
        return B(D(pair.Lo) + D(pair.Hi));
    }

    // minsd: the first operand only when it compares less; otherwise the second (NaN, equal).
    static ulong MinSd(ulong a, ulong b) => D(a) < D(b) ? a : b;
}
