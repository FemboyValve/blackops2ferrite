namespace T6.Game;

// ============================================================================
// __libm_sse2_acosf (t6mp 00a75a0c) and __libm_sse2_atanf (t6mp 00a77c8f): the statically linked CRT's SSE2
// single-precision inverse cosine and tangent, transcribed step by step (each SSE scalar step is one C# float or double
// operation, in the retail order). MathF.Acos / MathF.Atan are NOT bit-identical to them: a unicorn sweep of t6mp's own
// routines differs from the correctly rounded result in about 1 of 1500 acosf and 1 of 20000 atanf inputs, so code that
// must match retail bit for bit calls these. The tables are read from the image: acosf 00cdeb00 (256 floats) and 00cde300
// (512 floats, a { hi, lo } pair per interval), the constants 00cdef00 / 00cdef10 / 00cdef20 (pi/2, -pi and pi as lo / hi
// pairs); atanf 00ce4788 (178 doubles: atan of each interval midpoint, the last one pi/2).
// Tests/WeaponOracle/drone_oracle.py writes input / output pairs of t6mp's own routines (unicorn) into
// GMissileDroneOracle.g.cs; suite `missile-drone-oracle` replays them bit for bit.
// ============================================================================

internal static class SseInverseTrig
{
    static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
    static uint B(float value) => BitConverter.SingleToUInt32Bits(value);
    static double D(ulong bits) => BitConverter.UInt64BitsToDouble(bits);
    static ulong Q(double value) => BitConverter.DoubleToUInt64Bits(value);

    const uint PiOver2Lo = 0xb42eef4c, PiOver2Hi = 0x3fc90fdc;   // 00cdef00 / 00cdef04
    const uint NegPiLo = 0x33bbbd2e, NegPiHi = 0xc0490fdb;       // 00cdef10 / 00cdef14
    const uint PiLo = 0xb3bbbd2e, PiHi = 0x40490fdb;             // 00cdef20 / 00cdef24
    const uint Sixth = 0x3e2aaaab, NegSixth = 0xbe2aaaab;        // immediates in 00a75a8e / 00a75bb5
    const uint NegC5 = 0xbd99999a, NegC7 = 0xbd36db6e;           // immediates in 00a75c17 / 00a75cac

    // 00cdeb00
    static readonly uint[] s_acosScale =
    [
        0x3f7f7dddu, 0x3f7f79cbu, 0x3f7f75a9u, 0x3f7f7176u, 0x3f7f6d34u, 0x3f7f68e1u, 0x3f7f647fu, 0x3f7f600cu,
        0x3f7f5b89u, 0x3f7f56f6u, 0x3f7f5253u, 0x3f7f4da0u, 0x3f7f48dcu, 0x3f7f4409u, 0x3f7f3f25u, 0x3f7f3a32u,
        0x3f7f352eu, 0x3f7f301au, 0x3f7f2af5u, 0x3f7f25c1u, 0x3f7f207cu, 0x3f7f1b28u, 0x3f7f15c3u, 0x3f7f104eu,
        0x3f7f0ac9u, 0x3f7f0533u, 0x3f7eff8eu, 0x3f7ef9d8u, 0x3f7ef412u, 0x3f7eee3cu, 0x3f7ee855u, 0x3f7ee25fu,
        0x3f7edc58u, 0x3f7ed641u, 0x3f7ed01au, 0x3f7ec9e2u, 0x3f7ec39au, 0x3f7ebd43u, 0x3f7eb6dau, 0x3f7eb062u,
        0x3f7ea9d9u, 0x3f7ea340u, 0x3f7e9c97u, 0x3f7e95deu, 0x3f7e8f14u, 0x3f7e883au, 0x3f7e8150u, 0x3f7e7a55u,
        0x3f7e734bu, 0x3f7e6c30u, 0x3f7e6504u, 0x3f7e5dc8u, 0x3f7e567cu, 0x3f7e4f20u, 0x3f7e47b3u, 0x3f7e4036u,
        0x3f7e38a9u, 0x3f7e310bu, 0x3f7e295du, 0x3f7e219fu, 0x3f7e19d0u, 0x3f7e11f1u, 0x3f7e0a02u, 0x3f7e0202u,
        0x3f7df5e4u, 0x3f7de582u, 0x3f7dd4deu, 0x3f7dc3f9u, 0x3f7db2d2u, 0x3f7da169u, 0x3f7d8fbfu, 0x3f7d7dd3u,
        0x3f7d6ba4u, 0x3f7d5934u, 0x3f7d4682u, 0x3f7d338du, 0x3f7d2057u, 0x3f7d0cdeu, 0x3f7cf923u, 0x3f7ce526u,
        0x3f7cd0e6u, 0x3f7cbc64u, 0x3f7ca7a0u, 0x3f7c9298u, 0x3f7c7d4fu, 0x3f7c67c2u, 0x3f7c51f3u, 0x3f7c3be1u,
        0x3f7c258bu, 0x3f7c0ef3u, 0x3f7bf818u, 0x3f7be0fau, 0x3f7bc999u, 0x3f7bb1f4u, 0x3f7b9a0cu, 0x3f7b81e0u,
        0x3f7b6972u, 0x3f7b50bfu, 0x3f7b37c9u, 0x3f7b1e8fu, 0x3f7b0511u, 0x3f7aeb50u, 0x3f7ad14au, 0x3f7ab701u,
        0x3f7a9c73u, 0x3f7a81a1u, 0x3f7a668bu, 0x3f7a4b30u, 0x3f7a2f91u, 0x3f7a13adu, 0x3f79f785u, 0x3f79db18u,
        0x3f79be66u, 0x3f79a16fu, 0x3f798433u, 0x3f7966b2u, 0x3f7948ecu, 0x3f792ae1u, 0x3f790c90u, 0x3f78edf9u,
        0x3f78cf1du, 0x3f78affbu, 0x3f789094u, 0x3f7870e6u, 0x3f7850f3u, 0x3f7830b9u, 0x3f781039u, 0x3f77ef73u,
        0x3f77bdc6u, 0x3f777a92u, 0x3f773643u, 0x3f76f0d7u, 0x3f76aa4eu, 0x3f7662a8u, 0x3f7619e2u, 0x3f75cffbu,
        0x3f7584f4u, 0x3f7538cau, 0x3f74eb7eu, 0x3f749d0cu, 0x3f744d76u, 0x3f73fcb9u, 0x3f73aad4u, 0x3f7357c6u,
        0x3f73038eu, 0x3f72ae2bu, 0x3f72579cu, 0x3f71ffdeu, 0x3f71a6f2u, 0x3f714cd5u, 0x3f70f186u, 0x3f709505u,
        0x3f70374fu, 0x3f6fd863u, 0x3f6f7840u, 0x3f6f16e4u, 0x3f6eb44eu, 0x3f6e507cu, 0x3f6deb6du, 0x3f6d851fu,
        0x3f6d1d90u, 0x3f6cb4bfu, 0x3f6c4aaau, 0x3f6bdf50u, 0x3f6b72afu, 0x3f6b04c4u, 0x3f6a958fu, 0x3f6a250cu,
        0x3f69b33cu, 0x3f69401au, 0x3f68cba7u, 0x3f6855deu, 0x3f67dec0u, 0x3f676649u, 0x3f66ec77u, 0x3f667148u,
        0x3f65f4bbu, 0x3f6576ccu, 0x3f64f77au, 0x3f6476c2u, 0x3f63f4a1u, 0x3f637117u, 0x3f62ec1fu, 0x3f6265b7u,
        0x3f61dddeu, 0x3f61548fu, 0x3f60c9cau, 0x3f603d8au, 0x3f5fafcdu, 0x3f5f2091u, 0x3f5e8fd1u, 0x3f5dfd8du,
        0x3f5d1f44u, 0x3f5bf174u, 0x3f5abd55u, 0x3f5982ccu, 0x3f5841bdu, 0x3f56fa0cu, 0x3f55ab99u, 0x3f545645u,
        0x3f52f9efu, 0x3f519673u, 0x3f502badu, 0x3f4eb976u, 0x3f4d3fa6u, 0x3f4bbe13u, 0x3f4a3491u, 0x3f48a2f1u,
        0x3f470901u, 0x3f45668eu, 0x3f43bb62u, 0x3f420742u, 0x3f4049f2u, 0x3f3e8331u, 0x3f3cb2bbu, 0x3f3ad848u,
        0x3f38f38bu, 0x3f370432u, 0x3f3509e6u, 0x3f33044au, 0x3f30f2fbu, 0x3f2ed58fu, 0x3f2cab93u, 0x3f2a748du,
        0x3f282ff9u, 0x3f25dd49u, 0x3f237be4u, 0x3f210b21u, 0x3f1e8a4cu, 0x3f1bf89du, 0x3f19553eu, 0x3f169f3eu,
        0x3f13d599u, 0x3f10f72cu, 0x3f0e02b4u, 0x3f0af6cau, 0x3f07d1dau, 0x3f04921cu, 0x3f01358au, 0x3efb73a8u,
        0x3ef438a1u, 0x3eecb3cdu, 0x3ee4dde5u, 0x3edcae47u, 0x3ed41a8fu, 0x3ecb1610u, 0x3ec19108u, 0x3eb77774u,
        0x3eacaf47u, 0x3ea11576u, 0x3e9478e3u, 0x3e8690e3u, 0x3e6dd2cfu, 0x3e496528u, 0x3e1c4eb1u, 0x3db4d7acu,
    ];

    // 00cde300: a { hi, lo } pair per interval
    static readonly uint[] s_acosBase =
    [
        0x312e531au, 0x3d8115e0u, 0x339357e2u, 0x3d8316e0u, 0x34528608u, 0x3d8517e0u, 0x341e4c67u, 0x3d871900u,
        0x342e0407u, 0x3d891a20u, 0x312c824eu, 0x3d8b1b60u, 0x341d5bb5u, 0x3d8d1c80u, 0x33fe0cf3u, 0x3d8f1dc0u,
        0x3428b7f0u, 0x3d911f00u, 0x32dbaec5u, 0x3d932060u, 0x3458461fu, 0x3d9521a0u, 0x34602ed8u, 0x3d972300u,
        0x3350d911u, 0x3d992480u, 0x345562ceu, 0x3d9b25e0u, 0x3444bb0du, 0x3d9d2760u, 0x31517189u, 0x3d9f2900u,
        0x341209eau, 0x3da12a80u, 0x33e41d2fu, 0x3da32c20u, 0x34245b1du, 0x3da52dc0u, 0x3327dbdbu, 0x3da72f80u,
        0x317a7462u, 0x3da93140u, 0x334cee27u, 0x3dab3300u, 0x3438f42du, 0x3dad34c0u, 0x34161bfbu, 0x3daf36a0u,
        0x344bbb64u, 0x3db13880u, 0x33b5b61au, 0x3db33a80u, 0x3389079au, 0x3db53c80u, 0x3409beafu, 0x3db73e80u,
        0x332e53ccu, 0x3db940a0u, 0x332c403au, 0x3dbb42c0u, 0x340939acu, 0x3dbd44e0u, 0x338e375bu, 0x3dbf4720u,
        0x33cb8057u, 0x3dc14960u, 0x34663176u, 0x3dc34ba0u, 0x34497a15u, 0x3dc54e00u, 0x32852654u, 0x3dc75080u,
        0x343cbc92u, 0x3dc952e0u, 0x344ecca0u, 0x3dcb5560u, 0x338fc0ccu, 0x3dcd5800u, 0x33240e3bu, 0x3dcf5aa0u,
        0x33e68404u, 0x3dd15d40u, 0x331e9f92u, 0x3dd36000u, 0x338e8331u, 0x3dd562c0u, 0x34531bbeu, 0x3dd76580u,
        0x344c4333u, 0x3dd96860u, 0x334f1456u, 0x3ddb6b60u, 0x322aec46u, 0x3ddd6e60u, 0x33a41bbcu, 0x3ddf7160u,
        0x322f0418u, 0x3de17480u, 0x33599046u, 0x3de377a0u, 0x345577b2u, 0x3de57ac0u, 0x346939cau, 0x3de77e00u,
        0x33e5728bu, 0x3de98160u, 0x33e60aa9u, 0x3deb84c0u, 0x346b2d6cu, 0x3ded8820u, 0x345c4146u, 0x3def8ba0u,
        0x338ea1cbu, 0x3df18f40u, 0x3335b249u, 0x3df392e0u, 0x340fa4ddu, 0x3df59680u, 0x33de153cu, 0x3df79a40u,
        0x344caef8u, 0x3df99e00u, 0x3429a357u, 0x3dfba1e0u, 0x31df2e1bu, 0x3dfda5e0u, 0x3465c348u, 0x3dffa9c0u,
        0x34d48195u, 0x3e0157e0u, 0x33f8e032u, 0x3e035c20u, 0x34b47f9du, 0x3e056060u, 0x33ee9e48u, 0x3e0764e0u,
        0x34d801bcu, 0x3e096960u, 0x348de278u, 0x3e0b6e20u, 0x34434173u, 0x3e0d7300u, 0x342f2c36u, 0x3e0f7800u,
        0x34683dc8u, 0x3e117d20u, 0x34bb9a17u, 0x3e138260u, 0x33c9a5f4u, 0x3e1587e0u, 0x34dcf1afu, 0x3e178d60u,
        0x34bf9a22u, 0x3e199320u, 0x34decd38u, 0x3e1b9900u, 0x33fbe105u, 0x3e1d9f20u, 0x34e48b93u, 0x3e1fa540u,
        0x34d3fa8bu, 0x3e21aba0u, 0x330ddd01u, 0x3e23b240u, 0x34a2486eu, 0x3e25b8e0u, 0x348a1dbfu, 0x3e27bfc0u,
        0x34cdbb9au, 0x3e29c6c0u, 0x34634a9eu, 0x3e2bce00u, 0x3474c304u, 0x3e2dd560u, 0x34ec7a39u, 0x3e2fdce0u,
        0x34cc7ce7u, 0x3e31e4a0u, 0x3377d3deu, 0x3e33eca0u, 0x34e8876cu, 0x3e35f4a0u, 0x33b6ef06u, 0x3e37fd00u,
        0x34f33328u, 0x3e3a0560u, 0x33f633e3u, 0x3e3c0e20u, 0x330b6243u, 0x3e3e1700u, 0x3466efe9u, 0x3e402000u,
        0x3450b560u, 0x3e422940u, 0x34f4c312u, 0x3e4432a0u, 0x336b1d1du, 0x3e463c60u, 0x34e6f2eau, 0x3e484620u,
        0x342c56f3u, 0x3e4a5040u, 0x345f97ffu, 0x3e4c5a80u, 0x33e25d4bu, 0x3e4e6500u, 0x34b55480u, 0x3e506fa0u,
        0x34eaced9u, 0x3e527a80u, 0x34ddd603u, 0x3e5485a0u, 0x34933e05u, 0x3e569100u, 0x32fdf57eu, 0x3e589ca0u,
        0x34312de3u, 0x3e5aa860u, 0x34648cafu, 0x3e5cb460u, 0x3443a759u, 0x3e5ec0a0u, 0x33b0a6fau, 0x3e60cd20u,
        0x34d63818u, 0x3e62d9c0u, 0x3449e620u, 0x3e64e6c0u, 0x34dd53d6u, 0x3e66f3e0u, 0x3408b108u, 0x3e690160u,
        0x349f0430u, 0x3e6b0f00u, 0x34f25efau, 0x3e6d1ce0u, 0x3406ec37u, 0x3e6f2b20u, 0x34975bf9u, 0x3e713980u,
        0x34f32834u, 0x3e734820u, 0x3437ef70u, 0x3e755720u, 0x34d6ecceu, 0x3e776640u, 0x34525e5bu, 0x3e7975c0u,
        0x333f605cu, 0x3e7b8580u, 0x34e8562eu, 0x3e7d9560u, 0x34dfa5fdu, 0x3e7fa5a0u, 0x31c664acu, 0x3e80db20u,
        0x342d2035u, 0x3e8267c0u, 0x35738059u, 0x3e847900u, 0x3487860fu, 0x3e868b00u, 0x34465d89u, 0x3e889d80u,
        0x3552b69cu, 0x3e8ab080u, 0x34743428u, 0x3e8cc440u, 0x3506bb5eu, 0x3e8ed880u, 0x354617e9u, 0x3e90ed60u,
        0x338d7f2bu, 0x3e930300u, 0x350048c8u, 0x3e951920u, 0x34238657u, 0x3e973000u, 0x340ad120u, 0x3e994780u,
        0x35053730u, 0x3e9b5fa0u, 0x34d03cd3u, 0x3e9d7880u, 0x35635d53u, 0x3e9f9200u, 0x337280ccu, 0x3ea1ac60u,
        0x327d419du, 0x3ea3c760u, 0x355a7e90u, 0x3ea5e300u, 0x352bc479u, 0x3ea7ff80u, 0x35110db4u, 0x3eaa1cc0u,
        0x3523ea0du, 0x3eac3ac0u, 0xb1e60ea8u, 0x3eae59a0u, 0x353a11ecu, 0x3eb07920u, 0x3571f90fu, 0x3eb29980u,
        0x3540ae39u, 0x3eb4bac0u, 0x3482909eu, 0x3eb6dce0u, 0x350f3220u, 0x3eb8ffc0u, 0x35462c6bu, 0x3ebb2380u,
        0x3213fc1fu, 0x3ebd4840u, 0x34c01f1eu, 0x3ebf6dc0u, 0xb2716308u, 0x3ec19440u, 0x3573fe56u, 0x3ec3bb80u,
        0x34c9d382u, 0x3ec5e3e0u, 0x34d9dce8u, 0x3ec80d20u, 0x34298f27u, 0x3eca3760u, 0x353c093au, 0x3ecc6280u,
        0x348211ccu, 0x3ece8ec0u, 0x3558fa3cu, 0x3ed0bbe0u, 0x3523e4a9u, 0x3ed2ea20u, 0x35424266u, 0x3ed51960u,
        0x34aa06a0u, 0x3ed749c0u, 0x34fb1fb6u, 0x3ed97b20u, 0x34bb983bu, 0x3edbada0u, 0x33c0d758u, 0x3edde140u,
        0x354f610du, 0x3ee015e0u, 0x35270892u, 0x3ee24bc0u, 0x35430435u, 0x3ee482c0u, 0x348fa5c5u, 0x3ee6bb00u,
        0x34b506abu, 0x3ee8f460u, 0x3402df52u, 0x3eeb2f00u, 0x3540aa09u, 0x3eed6ac0u, 0x34c25df1u, 0x3eefa7e0u,
        0x3426ec6fu, 0x3ef1e640u, 0x3484cd33u, 0x3ef425e0u, 0x3553f1a1u, 0x3ef666c0u, 0x32f91da0u, 0x3ef8a920u,
        0x3300a653u, 0x3efaecc0u, 0xb0ec204eu, 0x3efd31c0u, 0x33ceb32bu, 0x3eff7820u, 0x35c19f59u, 0x3f00dfe0u,
        0x35b46b8fu, 0x3f020480u, 0x35787ed0u, 0x3f0329e0u, 0x34c1cae3u, 0x3f045000u, 0x35e8c887u, 0x3f0576c0u,
        0x35742915u, 0x3f073280u, 0x34bf4cdbu, 0x3f0984e0u, 0x35b85905u, 0x3f0bda60u, 0x35e7ff5au, 0x3f0e3340u,
        0x359b6ce9u, 0x3f108fa0u, 0x35b816dbu, 0x3f12ef80u, 0x34b32f78u, 0x3f155320u, 0x35f24a27u, 0x3f17ba60u,
        0x33be166bu, 0x3f1a25c0u, 0x358821eeu, 0x3f1c9500u, 0x35819a51u, 0x3f1f0880u, 0x347d28a0u, 0x3f218060u,
        0x35974807u, 0x3f23fca0u, 0x34b09d1au, 0x3f267da0u, 0x34c637e0u, 0x3f290360u, 0x33b8f430u, 0x3f2b8e20u,
        0x34c108f9u, 0x3f2e1e00u, 0x34a46ffbu, 0x3f30b340u, 0x35946b5au, 0x3f334e00u, 0x349bea06u, 0x3f35eea0u,
        0x35addb1cu, 0x3f389520u, 0x340312f1u, 0x3f3b4200u, 0x3524b6adu, 0x3f3df540u, 0x359676acu, 0x3f40af40u,
        0x34840107u, 0x3f437060u, 0x3535c913u, 0x3f4638c0u, 0x35d51104u, 0x3f4908c0u, 0x35187adcu, 0x3f4be0e0u,
        0x35ad2d7fu, 0x3f4ec140u, 0x344bf0ffu, 0x3f51aa80u, 0x35ed1479u, 0x3f549cc0u, 0x35c449c1u, 0x3f5798c0u,
        0x3582f3ffu, 0x3f5a9ee0u, 0x3538e583u, 0x3f5dafa0u, 0x35dcef1fu, 0x3f60cb80u, 0x35f408f7u, 0x3f63f340u,
        0x321c5367u, 0x3f6727a0u, 0x35e23d8eu, 0x3f6a6900u, 0x3300f050u, 0x3f6db8a0u, 0x356d4bdeu, 0x3f711700u,
        0x331d8c12u, 0x3f748560u, 0x35215b89u, 0x3f7804a0u, 0x35f4b15du, 0x3f7b9600u, 0x35adddd1u, 0x3f7f3b00u,
        0x358d911eu, 0x3f817a80u, 0x34df19d4u, 0x3f8362e0u, 0x36184dc0u, 0x3f855780u, 0x361f0ff6u, 0x3f8759a0u,
        0x35e5535bu, 0x3f896a80u, 0x33c2901au, 0x3f8b8ba0u, 0x35ceea06u, 0x3f8dbea0u, 0x359e62d3u, 0x3f9005c0u,
        0x3663dac0u, 0x3f926360u, 0x364ce2dfu, 0x3f94dac0u, 0x363eb1fdu, 0x3f976fa0u, 0x3648dd22u, 0x3f9a26e0u,
        0x36692ed3u, 0x3f9d06e0u, 0x365cf155u, 0x3fa01840u, 0x354738c5u, 0x3fa36720u, 0x3507c40bu, 0x3fa70540u,
        0x36767063u, 0x3fab0f40u, 0x35bffa16u, 0x3fafb8e0u, 0x34c6444eu, 0x3fb57260u, 0x364ee4a3u, 0x3fbdbe80u,
    ];

    // 00ce4788
    static readonly ulong[] s_atanTable =
    [
        0x0000000000000000UL, 0x3fa07e89e3abee7eUL, 0x3fa17e41b2bdeb61UL, 0x3fa27df0c70b94dfUL,
        0x3fa37d96a1875a50UL, 0x3fa47d32c33f3cb4UL, 0x3fa57cc4ad5e46d1UL, 0x3fa67c4be12e0476UL,
        0x3fa77bc7e017f8dbUL, 0x3fa87b382ba71414UL, 0x3fa97a9c4589278dUL, 0x3faa79f3af90597cUL,
        0x3fab793debb49750UL, 0x3fac787a7c1506fdUL, 0x3fad77a8e2f9772cUL, 0x3fae76c8a2d3ce3cUL,
        0x3faf75d93e417809UL, 0x3fb07a2a58a0c16fUL, 0x3fb1790a88aca931UL, 0x3fb277c80c02ec4dUL,
        0x3fb37660f1a6b5d8UL, 0x3fb474d34a4bbb9dUL, 0x3fb5731d286c4ecbUL, 0x3fb6713ca05f38b3UL,
        0x3fb76f2fc86d613dUL, 0x3fb86cf4b8e73cbfUL, 0x3fb96a898c39fefbUL, 0x3fba67ec5f04910aUL,
        0x3fbb651b502c480aUL, 0x3fbc621480f15a6aUL, 0x3fbd5ed6150311dcUL, 0x3fbe5b5e3293b7cfUL,
        0x3fbf57ab026c3a90UL, 0x3fc068d584212b3eUL, 0x3fc1646541060850UL, 0x3fc25f6e171a535cUL,
        0x3fc359e8edeb99a4UL, 0x3fc453cec6092a9eUL, 0x3fc54d18ba11570aUL, 0x3fc645bfffb3aa74UL,
        0x3fc73dbde8a7d202UL, 0x3fc8350be398ebc8UL, 0x3fc92ba37d050272UL, 0x3fca217e601081a6UL,
        0x3fcb1696574d780cUL, 0x3fcc0ae54d768467UL, 0x3fccfe654e1d5395UL, 0x3fcdf110864c9d9eUL,
        0x3fcee2e1451d980dUL, 0x3fd025fa510665b6UL, 0x3fd1151a362431caUL, 0x3fd2025567e47c96UL,
        0x3fd2ed987a823cfeUL, 0x3fd3d6d129271134UL, 0x3fd4bdee586890e7UL, 0x3fd5a2e0175e0f4eUL,
        0x3fd685979f5fa6feUL, 0x3fd7660752817502UL, 0x3fd84422b8df95d7UL, 0x3fd91fde7cd0c662UL,
        0x3fd9f93066168002UL, 0x3fdad00f5422058bUL, 0x3fdba473378624a5UL, 0x3fdc76550aad71f9UL,
        0x3fdd45aec9ec862bUL, 0x3fde77eb7f175a34UL, 0x3fe0039c73c1a40cUL, 0x3fe0c6145b5b43daUL,
        0x3fe1835a88be7c13UL, 0x3fe23b71e2cc9e6aUL, 0x3fe2ee628406cbcaUL, 0x3fe39c391cd4171aUL,
        0x3fe445065b795b56UL, 0x3fe4e8de5bb6ec04UL, 0x3fe587d81f732fbbUL, 0x3fe6220d115d7b8eUL,
        0x3fe6b798920b3d99UL, 0x3fe748978fba8e0fUL, 0x3fe7d528289fa093UL, 0x3fe85d69576cc2c5UL,
        0x3fe8e17aa99cc05eUL, 0x3fe9a000a935bd8eUL, 0x3fea908afa5b1d4aUL, 0x3feb7291b4e25bdaUL,
        0x3fec470abf2d3d01UL, 0x3fed0ee2253886a6UL, 0x3fedcaf82dc1a6f4UL, 0x3fee7c2042350f87UL,
        0x3fef232073aeb172UL, 0x3fefc0b171ec926cUL, 0x3ff02abf692f6d0cUL, 0x3ff07113c6a93a21UL,
        0x3ff0b39f4eca23aeUL, 0x3ff0f2a5d9fff026UL, 0x3ff12e65fa32aaedUL, 0x3ff167195a203265UL,
        0x3ff19cf51b0603ddUL, 0x3ff1e8d473c5d5caUL, 0x3ff245b4faf23111UL, 0x3ff29a33f97bdbeaUL,
        0x3ff2e75728833a54UL, 0x3ff32dfe01c11c21UL, 0x3ff36ee7f2a24644UL, 0x3ff3aab98641f26bUL,
        0x3ff3e200aea00d99UL, 0x3ff41538521b2f98UL, 0x3ff444cb3d7d780cUL, 0x3ff4711695fedde2UL,
        0x3ff49a6be20c3a52UL, 0x3ff4c112bb9f7c63UL, 0x3ff4e54a3b8e6cf8UL, 0x3ff5074a2a612ac3UL,
        0x3ff5274400eea72bUL, 0x3ff553ce48a04765UL, 0x3ff58990974dfc9bUL, 0x3ff5b9c9494c0d73UL,
        0x3ff5e545b9b1a4c8UL, 0x3ff60cadf03e444dUL, 0x3ff6308ca2a1ee29UL, 0x3ff6515542adf35bUL,
        0x3ff66f689fe6ecd7UL, 0x3ff68b187b9d2c61UL, 0x3ff6a4aa53aac449UL, 0x3ff6bc59952bf3b1UL,
        0x3ff6d2595b4f5943UL, 0x3ff6e6d5d4f4d24bUL, 0x3ff6f9f5650fd3efUL, 0x3ff70bd98cd96433UL,
        0x3ff71c9fab4414b2UL, 0x3ff733e83ec95ff3UL, 0x3ff74fe3c2f08578UL, 0x3ff768e250aec6fcUL,
        0x3ff77f57d148f11cUL, 0x3ff793a1f5a56d14UL, 0x3ff7a60d4728e3daUL, 0x3ff7b6d8e630ad5eUL,
        0x3ff7c63958a05d02UL, 0x3ff7d45aab9c6633UL, 0x3ff7e16216f80625UL, 0x3ff7ed6f431b596fUL,
        0x3ff7f89d48cc7f43UL, 0x3ff803037bd17135UL, 0x3ff80cb60cd9f7edUL, 0x3ff815c68beac681UL,
        0x3ff81e445233973dUL, 0x3ff82a0ae7eef9ffUL, 0x3ff8382dca698943UL, 0x3ff844caa6e36176UL,
        0x3ff8501d43dec744UL, 0x3ff85a55cb2f0384UL, 0x3ff8639b79e21172UL, 0x3ff86c0e99b54aa8UL,
        0x3ff873c9fa1e3b82UL, 0x3ff87ae40d675cb3UL, 0x3ff8816fc2fd657aUL, 0x3ff8877d307f1995UL,
        0x3ff88d1a160b268fUL, 0x3ff8925246ca8b4cUL, 0x3ff8972ffc482372UL, 0x3ff89bbc196ec7feUL,
        0x3ff89ffe60cd476eUL, 0x3ff8a5e605023121UL, 0x3ff8acfc29bfd496UL, 0x3ff8b34e55aadb0bUL,
        0x3ff8b8faa7b0a723UL, 0x3ff8be195fd5d56cUL, 0x3ff8c2be3c4b60d8UL, 0x3ff8c6f9798d1971UL,
        0x3ff8cad891303322UL, 0x3ff8ce66ca04c5b0UL, 0x3ff8d1ada6566ed2UL, 0x3ff8d4b5393c8053UL,
        0x3ff8d7846951342fUL, 0x3ff8da21256028f4UL, 0x3ff8dc908e5fe989UL, 0x3ff8ded7192b0f61UL,
        0x3ff8e0f8a9ce0f88UL, 0x3ff921fb54442d18UL,
    ];

    // ===== t6mp 00a75a0c: __libm_sse2_acosf =====
    public static float acosf(float x)
    {
        uint xb = B(x), ax = xb & 0x7fffffffu, sign = xb & 0x80000000u;
        if (unchecked(ax - 0x3d800000u) < 0x1ddb3d7u)                       // 1/16 <= |x| < 0.866
        {
            float s = MathF.Sqrt(1.0f - x * x);                              // 00a75a42..00a75a54
            uint k = ((ax - 0x3d800000u) >> 16 & 0x1feu) >> 1;               // 00a75a58..00a75a6a
            float scale = F(s_acosScale[k]);
            float mid = F((xb & 0xfffe0000u) | 0x10000u);                   // 00a75a72..00a75a75
            float d = (x - mid) * (x + mid) / (x * scale + mid * s);         // 00a75a82..00a75aae
            float e = mid * s - x * scale;                                   // 00a75ab2
            float p0 = F(PiOver2Lo) - F(s_acosBase[2 * k] ^ sign);           // 00a75ad0..00a75ad3 (subps)
            float p1 = F(PiOver2Hi) - F(s_acosBase[2 * k + 1] ^ sign);
            float h = p1 - d;                                                // 00a75ae4
            float err = d - (p1 - h);                                        // 00a75ae8..00a75aec
            float r = F(Sixth) * e * (e * e) + p0;                           // 00a75abf..00a75adb
            r -= err;                                                        // 00a75af0
            return r + h;                                                    // 00a75af4
        }
        if (unchecked(ax - 0x3f5db3d7u) < 0x204c29u)                       // 0.866 <= |x| < 0.9921875
        {
            float xt = F(xb & 0xfffff000u);                                  // 00a75b0b..00a75b19
            float lo = x - xt;
            float b = 1.0f - xt * xt;                                        // 00a75b2c..00a75b34
            float a = (x + xt) * lo;                                         // 00a75b30..00a75b38
            float s = MathF.Sqrt(b - a);                                     // 00a75b41..00a75b45
            float sm = F((B(s) & 0xfffe0000u) | 0x10000u | sign);            // 00a75b49..00a75b61
            uint k = (((B(s) >> 16) - 0x3d80u) & 0xfffeu) >> 1;              // 00a75b5c..00a75b7b
            float s1 = s * F(s_acosScale[k]);                                // 00a75b81
            float e = xt * sm - s1 + lo * sm;                                // 00a75b8a..00a75ba1
            float q = (b - sm * sm - a) / (s1 + s1 + e);                     // 00a75b92..00a75bbe
            bool negative = sign != 0;
            float w0 = F(s_acosBase[2 * k]) + (negative ? F(NegPiLo) : 0.0f);      // 00a75b9a, 00a75bd6 (addps)
            float w1 = F(s_acosBase[2 * k + 1]) + (negative ? F(NegPiHi) : 0.0f);
            float r = F(NegSixth) * e * (e * e) + w0;                        // 00a75bca..00a75bd9
            r += q;                                                          // 00a75beb
            r += w1;                                                         // 00a75bef
            return F(B(r) ^ sign);                                           // 00a75bf3
        }
        if (unchecked(ax - 0x37800000u) < 0x6000000u)                      // 2^-16 <= |x| < 1/16
        {
            float x2 = x * x, x4 = x2 * x2;
            float t = x - F(PiOver2Hi);                                      // 00a75c4a
            float r = x4 * (F(NegC5) * x);                                   // 00a75c4e
            float u = F(PiOver2Hi) + t;                                      // 00a75c52
            float v = F(NegSixth) * x * x2 + F(PiOver2Lo);                   // 00a75c46, 00a75c56
            float w = x - u;                                                 // 00a75c5a
            r += v;
            r -= w;
            return r - t;                                                    // 00a75c5e..00a75c66
        }
        if (unchecked(ax - 0x3f7e0000u) < 0x20000u)                        // 0.9921875 <= |x| < 1
        {
            float y = 0.5f - F(ax) * 0.5f;                                   // 00a75c9b..00a75ca8
            float s = MathF.Sqrt(y);
            float poly = F(NegSixth) + F(NegC5) * y + F(NegC7) * (y * y);    // 00a75cbe..00a75cef
            poly *= y;                                                       // 00a75cfa
            float st = F(B(s) & 0xfffff000u);
            float corr = (y - st * st - (s - st) * (s + st)) / s;            // 00a75d06..00a75d27
            float s2 = s + s;
            bool negative = sign != 0;
            float r = poly * s2 + (negative ? F(PiLo) : 0.0f);               // 00a75d2f..00a75d33
            r -= corr;
            r -= s2;
            r = (negative ? F(PiHi) : 0.0f) + r;                             // 00a75d52
            return F(B(r) ^ (negative ? 0u : 0x80000000u));                 // 00a75d37..00a75d56
        }
        if (ax < 0x37800000u)                                              // |x| < 2^-16: pi/2 - x in two parts
        {
            float t = x - F(PiOver2Hi);
            float u = F(PiOver2Hi) + t - x;
            return F(PiOver2Lo) + u - t;                                     // 00a75d89..00a75db3
        }
        if (ax == 0x3f800000u)                                             // 00a75dc0: acos(1) = 0, acos(-1) = pi
            return sign != 0 ? F(PiHi) + F(PiLo) : 0.0f + 0.0f;
        if (ax > 0x7f800000u)
            return x + 0.0f;                                                 // 00a75db8: NaN
        return 0.0f * float.PositiveInfinity;                                // 00a75d78: |x| > 1, the default NaN
    }

    // ===== t6mp 00a77c8f: __libm_sse2_atanf =====
    public static float atanf(float x)
    {
        uint xb = B(x);
        uint high = xb >> 16, exponent = high & 0x7ff8u;
        if (unchecked(exponent - 0x3d00u) <= 0x22f8u)                      // 2^-5 <= |x| < 2^64: in double precision
        {
            double c = D((ulong)((xb & 0x7ff80000u) + 0x1c0000000UL) << 29); // 00a77ce2..00a77cf4: |x| kept to 4 mantissa bits
            double a = D((ulong)((xb & 0x7fffffffu) + 0x1c0000000UL) << 29);
            bool small = !(64.0 <= c);                                       // 00a77d03 cmpnlesd
            c = D(Q(c) | 0x800000000000UL);                                  // 00a77d08: the interval midpoint (00ce4d20)
            c = c < 64.0 ? c : 64.0;                                         // 00a77d18 minsd
            double t = ((small ? a : 0.0) - c) / (a * c + (small ? 1.0 : 0.0));   // 00a77d1c..00a77d30 (00ce4d18 = 1)
            ulong signBit = (ulong)(high & 0x8000u) << 48;
            double table = D(s_atanTable[(Q(c) >> 48) - 0x3f9f] ^ signBit);    // 00a77d34..00a77d5a
            double st = D(Q(t) ^ signBit);
            return (float)(t * t * (D(0xbfd5555555555555UL) * st) + (st + table));   // 00a77d5e..00a77d76 (00ce4d28 = -1/3)
        }
        if (unchecked(exponent - 0x1f80u) <= 0x407fu)                      // 2^-64 <= |x| < 2^-5: single precision
        {
            float ax = F(xb & 0x7fffffffu);
            float x2 = ax * ax;
            float cubic = F(0xbeaaaaabu) * x * x2;                           // 00a77d9d, 00a77dad
            return x + (x2 * x2 * (F(0x3e4ccccdu) * x) + cubic);            // 00a77da1..00a77db9
        }
        if (exponent < 0x5f80u)
            return x;                                                        // 00a77dcc: tiny (the discarded square only raises flags)
        if (exponent <= 0x7f7fu || (xb & 0x7fffffffu) == 0x7f800000u)      // 00a77dff: +-pi/2
        {
            uint sign = xb & 0x80000000u;
            return F(0x33a22168u | sign) + F(0x3fc90fdau | sign);
        }
        return x + x;                                                        // 00a77e2a: NaN
    }
}
