using T6.Content.Hks;
using T6.Content.Loader;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// lui_pc/lui_globals.cpp: the 15 C functions LUI::LUI_Init (t6mp 005501e0) installs as Lua globals, the two __gc
// handlers LUI registers (UIElement userdata, AnimationState), and the LUI_math.obj helpers they use. Unit S7-INIT.
//
// Retail names: the closure debug names LUI_Init registers ("(LUI_LuaCall_Rotate)" ...) and the prototype's LUI.obj /
// LUI_math.obj map symbols, each adopted after the t6mp body was matched (see the banners). Argument reads follow
// retail exactly: an argument slot at or beyond top reads as 0 / NULL (no nil test) unless the banner says otherwise.
// The draw bodies (LUI_DrawRectangle_desc 0042dd00, LUI_DrawText_desc 005ceb00), R_TextWidth (00733360) and the
// stencil / scissor render commands belong to LUI part 2 (LuiRender*.cs).
// ============================================================================

internal static partial class Lui
{
    // t6mp addresses of the C functions this file defines (the values LUI_Init stores in closures).
    public const uint T6_LUI_LuaCall_ConstructLUIElement = 0x0096a1b0;
    public const uint T6_LUI_LuaCall_Rotate = 0x00968620;
    public const uint T6_LUI_LuaCall_Zoom = 0x00968830;
    public const uint T6_LUI_LuaCall_UndoLastTransformation = 0x009689f0;
    public const uint T6_LUI_LuaCall_RegisterMaterial = 0x00968a20;
    public const uint T6_LUI_LuaCall_RegisterFont = 0x00968aa0;
    public const uint T6_LUI_LuaCall_RegisterOpenedMenu = 0x00968b30;
    public const uint T6_LUI_LuaCall_UnregisterOpenedMenu = 0x00968bd0;
    public const uint T6_LUI_LuaCall_ProjectRootCoordinate = 0x0096a6a0;
    public const uint T6_LUI_LuaCall_GetTextDimensions = 0x00968e80;
    public const uint T6_LUI_LuaCall_DrawRectangle = 0x0096d420;
    public const uint T6_LUI_LuaCall_DrawText = 0x0096d610;
    public const uint T6_LUI_LuaCall_UseStencil = 0x00968e30;
    public const uint T6_LUI_LuaCall_LUIElement_GC = 0x0096d2d0;
    public const uint T6_LUI_LuaCall_AnimationState_GC = 0x0096d280;

    // ===========================================================================
    // LUI_math.obj (prototype names LUI::LUI_Matrix_* / LUI_Vector*, matched on the t6mp bodies: argument shapes and
    // the arithmetic). Operand order is the t6mp instruction order, so float rounding matches (each C# float operation
    // rounds to float32 as the SSE scalar instructions do; the JIT does not contract to FMA).
    // ===========================================================================

    // t6mp 00511fb0: LUI::LUI_Matrix_Copy(src, dst).
    public static void LUI_Matrix_Copy(ReadOnlySpan<float> src, Span<float> dst)
    {
        for (int i = 0; i < 16; ++i)
            dst[i] = src[i];
    }

    // t6mp 006f8f00: LUI::LUI_Matrix_LoadIdentity.
    public static void LUI_Matrix_LoadIdentity(Span<float> m)
    {
        m[0] = 1.0f; m[1] = 0.0f; m[2] = 0.0f; m[3] = 0.0f;
        m[4] = 0.0f; m[5] = 1.0f; m[6] = 0.0f; m[7] = 0.0f;
        m[8] = 0.0f; m[9] = 0.0f; m[10] = 1.0f; m[11] = 0.0f;
        m[12] = 0.0f; m[13] = 0.0f; m[14] = 0.0f; m[15] = 1.0f;
    }

    // t6mp 005105c0: LUI::LUI_Matrix_MultiplyVector(m, v, out): out = m * v.
    public static void LUI_Matrix_MultiplyVector(ReadOnlySpan<float> m, ReadOnlySpan<float> v, Span<float> @out)
    {
        @out[0] = m[1] * v[1] + m[0] * v[0] + m[2] * v[2] + m[3] * v[3];
        @out[1] = m[5] * v[1] + m[4] * v[0] + m[6] * v[2] + m[7] * v[3];
        @out[2] = m[9] * v[1] + m[8] * v[0] + m[10] * v[2] + m[11] * v[3];
        @out[3] = m[13] * v[1] + m[12] * v[0] + m[14] * v[2] + m[15] * v[3];
    }

    // t6mp 006b6c40: LUI::LUI_Matrix_Multiply(a, b, out): out = a * b.
    public static void LUI_Matrix_Multiply(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> @out)
    {
        @out[0] = a[0] * b[0] + b[4] * a[1] + a[2] * b[8] + a[3] * b[12];
        @out[1] = b[5] * a[1] + b[1] * a[0] + b[9] * a[2] + a[3] * b[13];
        @out[2] = b[6] * a[1] + b[2] * a[0] + a[2] * b[10] + a[3] * b[14];
        @out[3] = a[0] * b[3] + b[7] * a[1] + a[2] * b[11] + b[15] * a[3];
        @out[4] = a[5] * b[4] + a[4] * b[0] + a[6] * b[8] + a[7] * b[12];
        @out[5] = b[5] * a[5] + b[1] * a[4] + b[9] * a[6] + a[7] * b[13];
        @out[6] = b[6] * a[5] + b[2] * a[4] + a[6] * b[10] + a[7] * b[14];
        @out[7] = a[5] * b[7] + a[4] * b[3] + a[6] * b[11] + a[7] * b[15];
        @out[8] = a[9] * b[4] + a[8] * b[0] + a[10] * b[8] + a[11] * b[12];
        @out[9] = b[5] * a[9] + b[1] * a[8] + b[9] * a[10] + a[11] * b[13];
        @out[10] = b[6] * a[9] + b[2] * a[8] + a[10] * b[10] + a[11] * b[14];
        @out[11] = a[9] * b[7] + a[8] * b[3] + a[10] * b[11] + a[11] * b[15];
        @out[12] = a[13] * b[4] + a[12] * b[0] + a[14] * b[8] + a[15] * b[12];
        @out[13] = b[5] * a[13] + b[1] * a[12] + b[9] * a[14] + a[15] * b[13];
        @out[14] = b[6] * a[13] + b[2] * a[12] + a[14] * b[10] + a[15] * b[14];
        @out[15] = a[13] * b[7] + a[12] * b[3] + a[14] * b[11] + a[15] * b[15];
    }

    // t6mp 006c4810: LUI::LUI_Matrix_Invert(m, out) -> bool. Cofactors, then the determinant from the first column; a
    // zero determinant returns false with the cofactors left in out (callers rely on that, see LUI_Resize).
    public static bool LUI_Matrix_Invert(ReadOnlySpan<float> m, Span<float> o)
    {
        float f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f13;
        float f14, f15, f16, f17, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27, f28, f29;
        float det;
        f13 = m[8];
        f1 = m[7];
        f2 = m[10];
        f3 = m[11];
        f4 = m[15];
        f5 = m[6];
        f14 = f4 * f2;
        f6 = m[2];
        f29 = m[1];
        f28 = m[5];
        f27 = m[9];
        f26 = m[13];
        f7 = m[14];
        f15 = f3 * f7;
        f8 = m[3];
        f16 = f5 * f4;
        f17 = f1 * f7;
        f18 = f5 * f3;
        f19 = f1 * f2;
        f9 = m[0];
        f10 = m[4];
        f11 = m[12];
        f20 = f6 * f4;
        f21 = f8 * f7;
        f22 = f6 * f3;
        f23 = f8 * f2;
        f24 = f6 * f1;
        f25 = f8 * f5;
        o[0] = f27 * f17 + f28 * f14 + f26 * f18;
        o[0] = o[0] - (f27 * f16 + f28 * f15 + f26 * f19);
        o[1] = f27 * f20 + f29 * f15 + f26 * f23;
        o[1] = o[1] - (f27 * f21 + f29 * f14 + f26 * f22);
        o[2] = f28 * f21 + f29 * f16 + f26 * f24;
        o[2] = o[2] - (f28 * f20 + f29 * f17 + f26 * f25);
        o[3] = f28 * f22 + f29 * f19 + f27 * f25;
        o[3] = o[3] - (f28 * f23 + f29 * f18 + f27 * f24);
        o[4] = f13 * f16 + f10 * f15 + f11 * f19;
        o[4] = o[4] - (f13 * f17 + f10 * f14 + f11 * f18);
        o[5] = f13 * f21 + f9 * f14 + f11 * f22;
        o[5] = o[5] - (f13 * f20 + f9 * f15 + f11 * f23);
        o[6] = f10 * f20 + f9 * f17 + f11 * f25;
        o[6] = o[6] - (f10 * f21 + f9 * f16 + f11 * f24);
        o[7] = f10 * f23 + f9 * f18 + f13 * f24;
        f14 = f13 * f26;
        o[7] = o[7] - (f10 * f22 + f9 * f19 + f13 * f25);
        f15 = f11 * f27;
        f16 = f10 * f26;
        f17 = f11 * f28;
        f18 = f10 * f27;
        f19 = f13 * f28;
        f26 = f9 * f26;
        f20 = f11 * f29;
        f27 = f9 * f27;
        f21 = f13 * f29;
        f28 = f9 * f28;
        f29 = f10 * f29;
        o[8] = f17 * f3 + f1 * f14 + f18 * f4;
        o[8] = o[8] - (f1 * f15 + f16 * f3 + f19 * f4);
        o[9] = f8 * f15 + f26 * f3 + f21 * f4;
        o[9] = o[9] - (f20 * f3 + f8 * f14 + f27 * f4);
        o[10] = f20 * f1 + f8 * f16 + f28 * f4;
        o[10] = o[10] - (f8 * f17 + f26 * f1 + f29 * f4);
        o[11] = f8 * f19 + f27 * f1 + f29 * f3;
        o[11] = o[11] - (f8 * f18 + f21 * f1 + f28 * f3);
        o[12] = f19 * f7 + f16 * f2 + f5 * f15;
        o[12] = o[12] - (f18 * f7 + f5 * f14 + f17 * f2);
        o[13] = f27 * f7 + f6 * f14 + f20 * f2;
        o[13] = o[13] - (f21 * f7 + f26 * f2 + f6 * f15);
        o[14] = f26 * f5 + f29 * f7 + f6 * f17;
        o[14] = o[14] - (f6 * f16 + f28 * f7 + f20 * f5);
        o[15] = (f6 * f18 + f28 * f2 + f21 * f5) - (f27 * f5 + f29 * f2 + f6 * f19);
        det = o[1] * f10 + f9 * o[0] + o[2] * f13 + f11 * o[3];
        if (det == 0.0f)
            return false;
        det = 1.0f / det;
        o[0] = det * o[0];
        o[1] = o[1] * det;
        o[2] = o[2] * det;
        o[3] = det * o[3];
        o[4] = o[4] * det;
        o[5] = o[5] * det;
        o[6] = o[6] * det;
        o[7] = det * o[7];
        o[8] = o[8] * det;
        o[9] = o[9] * det;
        o[10] = o[10] * det;
        o[11] = det * o[11];
        o[12] = o[12] * det;
        o[13] = o[13] * det;
        o[14] = o[14] * det;
        o[15] = det * o[15];
        return true;
    }

    // t6mp 006e97f0: LUI::LUI_Matrix_BuildTranslationMatrix(x, y, z, out): identity with the translation in m[3], m[7],
    // m[11].
    public static void LUI_Matrix_BuildTranslationMatrix(float x, float y, float z, Span<float> @out)
    {
        @out[3] = x;
        @out[7] = y;
        @out[0] = 1.0f; @out[1] = 0.0f; @out[2] = 0.0f;
        @out[4] = 0.0f; @out[5] = 1.0f; @out[6] = 0.0f;
        @out[8] = 0.0f; @out[9] = 0.0f; @out[10] = 1.0f;
        @out[11] = z;
        @out[12] = 0.0f; @out[13] = 0.0f; @out[14] = 0.0f; @out[15] = 1.0f;
    }

    // t6mp 0048f290: LUI::LUI_Matrix_BuildScaleMatrix(x, y, z, out).
    public static void LUI_Matrix_BuildScaleMatrix(float x, float y, float z, Span<float> @out)
    {
        @out[0] = x; @out[1] = 0.0f; @out[2] = 0.0f; @out[3] = 0.0f;
        @out[4] = 0.0f; @out[5] = y; @out[6] = 0.0f; @out[7] = 0.0f;
        @out[8] = 0.0f; @out[9] = 0.0f; @out[11] = 0.0f;
        @out[12] = 0.0f; @out[13] = 0.0f; @out[14] = 0.0f;
        @out[10] = z;
        @out[15] = 1.0f;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00489050: LUI::LUI_Matrix_BuildRotationMatrix(degrees, x, y, z, out), axis-angle. From the disassembly:
    // a = degrees * pi * (1/180) (two MULSS); c = cosf(a) (00a74613), 1 - c, s = sinf(a) (00a742b4); both are the CRT's
    // SSE2 float functions (__libm_sse2_cosf / __libm_sse2_sinf, LIBCMT _cosf_sse2_.obj / _sinf_sse2_.obj). The axis is
    // normalised ONLY when |x*x + y*y + z*z - 1| < 0.001 (COMISS 0.001 > |.|): a retail quirk, kept.
    // OPEN ITEM: the port evaluates cosf / sinf with MathF.Cos / MathF.Sin (the .NET runtime's CRT); LIBCMT's SSE2
    // kernels are not transcribed, so a last-ulp difference is possible for some angles.
    // ---------------------------------------------------------------------------
    public static void LUI_Matrix_BuildRotationMatrix(float degrees, float x, float y, float z, Span<float> @out)
    {
        float a = degrees * 3.1415927f * 0.0055555557f;
        float c = MathF.Cos(a);
        float omc = 1.0f - c;
        float s = MathF.Sin(a);
        float len2 = x * x + y * y + z * z;
        if (0.001f > MathF.Abs(len2 - 1.0f))
        {
            float r = 1.0f / MathF.Sqrt(len2);
            x = x * r;
            y = y * r;
            z = z * r;
        }
        @out[0] = x * x * omc + c;
        float t = x * y * omc;
        float sz = s * z;
        @out[4] = sz + t;
        @out[1] = t - sz;
        float sy = s * y;
        @out[5] = y * y * omc + c;
        float xz = x * z * omc;
        float sx = x * s;
        float yz = y * z * omc;
        @out[2] = sy + xz;
        @out[8] = xz - sy;
        @out[10] = z * z * omc + c;
        @out[3] = 0.0f;
        @out[6] = yz - sx;
        @out[7] = 0.0f;
        @out[9] = sx + yz;
        @out[11] = 0.0f;
        @out[12] = 0.0f;
        @out[13] = 0.0f;
        @out[14] = 0.0f;
        @out[15] = 1.0f;
    }

    // t6mp 006529b0: LUI::LUI_Vector3_DotProduct -> float returned in ST0; the callers keep the x87 value, so it is
    // returned as double (53-bit precision control, products of floats exact): z*z first, then x*x, then y*y.
    public static double LUI_Vector3_DotProduct(ReadOnlySpan<float> a, ReadOnlySpan<float> b) =>
        (double)a[2] * (double)b[2] + (double)a[0] * (double)b[0] + (double)a[1] * (double)b[1];

    // t6mp 00553aa0: LUI::LUI_Vector_NormalizeInPlace(float &x, float &y, float &z).
    public static void LUI_Vector_NormalizeInPlace(ref float x, ref float y, ref float z)
    {
        float vx = x;
        float s = 1.0f / MathF.Sqrt(vx * vx + y * y + z * z);
        x = s * vx;
        y = y * s;
        z = s * z;
    }

    // ===========================================================================
    // Transformations
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 00968460: LUI::LUI_Rotate(angle, axisX, axisY, axisZ, pivotX, pivotY, L) (retail name, prototype 82904388:
    // push a matrix level, translate to the pivot, rotate, translate back, flag the stencil level when the axis has an
    // x or y component; t6mp inlines LUI_Matrix_Push as `depth < 0x1f`).
    // ---------------------------------------------------------------------------
    public static void LUI_Rotate(float angle, float axisX, float axisY, float axisZ, float pivotX, float pivotY, uint L)
    {
        Span<float> a = stackalloc float[16];    // ESP+0
        Span<float> b = stackalloc float[16];    // ESP+0x40
        if (LUI_matrixDepth >= 0x1f)
        {
            hks_luaL_error(L, "Maximum transformation depth exceeded!"u8);
            return;
        }
        LUI_matrixDepth = LUI_matrixDepth + 1;
        LUI_Matrix_Copy(Mat(LUI_matrixStack(LUI_matrixDepth - 1)), Mat(LUI_matrixStack(LUI_matrixDepth)));
        LUI_Matrix_BuildTranslationMatrix(pivotX, pivotY, 0.0f, a);
        LUI_Matrix_Multiply(Mat(LUI_matrixStack(LUI_matrixDepth)), a, b);
        LUI_Matrix_BuildRotationMatrix(angle, axisX, axisY, axisZ, a);
        LUI_Matrix_Multiply(b, a, Mat(LUI_matrixStack(LUI_matrixDepth)));
        LUI_Matrix_BuildTranslationMatrix(-pivotX, -pivotY, 0.0f, a);
        LUI_Matrix_Multiply(Mat(LUI_matrixStack(LUI_matrixDepth)), a, b);
        LUI_Matrix_Copy(b, Mat(LUI_matrixStack(LUI_matrixDepth)));
        if (axisX != 0.0f || axisY != 0.0f)
            M.W8(LUI_stencilRect(LUI_stencilDepth) + HL.LUIStencilRect.transformed, 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00968760: LUI::LUI_Zoom(zoom, L) (retail name, prototype 82904638: push a level, translate by (0, 0, zoom *
    // -1.0), flag the stencil level).
    // ---------------------------------------------------------------------------
    public static void LUI_Zoom(float zoom, uint L)
    {
        Span<float> a = stackalloc float[16];
        Span<float> b = stackalloc float[16];
        if (LUI_matrixDepth >= 0x1f)
        {
            hks_luaL_error(L, "Maximum transformation depth exceeded!"u8);
            return;
        }
        LUI_matrixDepth = LUI_matrixDepth + 1;
        LUI_Matrix_Copy(Mat(LUI_matrixStack(LUI_matrixDepth - 1)), Mat(LUI_matrixStack(LUI_matrixDepth)));
        LUI_Matrix_BuildTranslationMatrix(0.0f, 0.0f, zoom * -1.0f, a);
        LUI_Matrix_Multiply(Mat(LUI_matrixStack(LUI_matrixDepth)), a, b);
        LUI_Matrix_Copy(b, Mat(LUI_matrixStack(LUI_matrixDepth)));
        M.W8(LUI_stencilRect(LUI_stencilDepth) + HL.LUIStencilRect.transformed, 1);
    }

    // t6mp 00968620: Rotate(angle, axisX, axisY, axisZ, pivotX, pivotY).
    public static int LUI_LuaCall_Rotate(uint L)
    {
        float a1 = LUI_ArgNumber(L, 1);
        float a2 = LUI_ArgNumber(L, 2);
        float a3 = LUI_ArgNumber(L, 3);
        float a4 = LUI_ArgNumber(L, 4);
        float a5 = LUI_ArgNumber(L, 5);
        float a6 = LUI_ArgNumber(L, 6);
        LUI_Rotate(a1, a2, a3, a4, a5, a6, L);
        return 0;
    }

    // t6mp 00968830: Zoom(z).
    public static int LUI_LuaCall_Zoom(uint L)
    {
        if (L_top(L) <= L_stackBase(L))
        {
            LUI_Zoom(0.0f, L);
            return 0;
        }
        LUI_Zoom(hks_tonumber_obj(L, getobj(L_stackBase(L))), L);
        return 0;
    }

    // t6mp 009689f0: UndoLastTransformation().
    public static int LUI_LuaCall_UndoLastTransformation(uint L)
    {
        if (0 < LUI_matrixDepth)
        {
            LUI_matrixDepth = LUI_matrixDepth - 1;
            return 0;
        }
        hks_luaL_error(L, "No transformations to undo!"u8);
        return 0;
    }

    // ===========================================================================
    // Assets
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 00734000 (descriptive; the renderer's Material_RegisterHandle entry used by LUI, read from the disassembly):
    // an empty name returns rgp.defaultMaterial (035cf1e8, the "$default" entry of R_InitMaterials' table 00d2aca0);
    // any other name tail-jumps to 00733fd0 = DB_FindXAssetHeader(ASSET_TYPE_MATERIAL, name, 1, -1). Callers pass
    // (name, 3, 1, -1); only the name is read.
    // ---------------------------------------------------------------------------
    public static uint LUI_Material_RegisterHandle_desc(ReadOnlySpan<byte> name)
    {
        var assets = RequireAssets();
        if (name.IsEmpty)
            return assets.DefaultMaterial;
        return assets.FindMaterial(name);
    }

    // t6mp 00733290: R_RegisterFont(name, imageTrack) = DB_FindXAssetHeader(ASSET_TYPE_FONT, name, 1, -1).font; the
    // second argument is not read (r_init.cpp).
    public static uint R_RegisterFont(ReadOnlySpan<byte> name, int imageTrack)
    {
        _ = imageTrack;
        return RequireAssets().FindFont(name);
    }

    // t6mp 00968a20: RegisterMaterial(name) -> light userdata, or nothing. The helper 0059ac60 (00734000 + always true)
    // is inlined here.
    public static int LUI_LuaCall_RegisterMaterial(uint L)
    {
        uint name;
        if (L_stackBase(L) < L_top(L))
        {
            name = hks_tolstring(L, L_stackBase(L), out _);
            if (name != 0)
            {
                uint material = LUI_Material_RegisterHandle_desc(CStr(name));
                L_push(L, HksObject.Of(HKS_TLIGHTUSERDATA, material));
                return 1;
            }
        }
        else
        {
            name = 0;
        }
        LUI_Interface_HKSLog("Error registering material "u8);
        LUI_Interface_HKSLog("%s"u8, name == 0 ? HksPrintfArg.Str("NULL"u8) : HksPrintfArg.CStr(name));
        LUI_Interface_HKSLog("\n"u8);
        return 0;
    }

    // t6mp 00968aa0: RegisterFont(name) -> light userdata. The helper 006194d0 is R_RegisterFont(name, 3) + always true,
    // so the failure path of the reference is dead in retail as well (not reachable, not transcribed).
    public static int LUI_LuaCall_RegisterFont(uint L)
    {
        uint name = L_stackBase(L) < L_top(L) ? hks_tolstring(L, L_stackBase(L), out _) : 0;
        uint font = R_RegisterFont(CStr(name), 3);
        L_push(L, HksObject.Of(HKS_TLIGHTUSERDATA, font));
        return 1;
    }

    // ===========================================================================
    // Opened-menu tracking
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 00968b30: LUI::LUI_LuaCall_RegisterOpenedMenu (retail name, prototype 82904ad8). (element, name): the first
    // empty record (name[0] == 0) of the 16 takes the element handle then the name (I_strncpyz 0x20). The element
    // argument is dereferenced without a NULL check, as in retail (a NULL handle faults: address 0 is unmapped).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_RegisterOpenedMenu(uint L)
    {
        var m = M;
        uint b = L_stackBase(L);
        uint handle = b < L_top(L) ? LUI_ObjPointer(b) : 0;
        uint name = b + 8 < L_top(L) ? hks_tolstring(L, b + 8, out _) : 0;
        for (int i = 0; i < 16; ++i)
        {
            uint rec = LUI_openedMenuData(i);
            if (m.U8(rec + HL.LUIOpenedMenuData.name) == 0)
            {
                m.W32(rec + HL.LUIOpenedMenuData.handleIndex, m.U32(handle));
                I_strncpyz(rec + HL.LUIOpenedMenuData.name, M.CString(name), 0x20);
                return 0;
            }
        }
        LUI_Interface_HKSLog("LUI WARNING: Too many menus opened. Data will not be tracked for menu: %s.\n"u8, HksPrintfArg.CStr(name));
        return 0;
    }

    // I_strncpyz(dest, src, destsize) (t6mp's qcommon helper): copy at most destsize - 1 bytes and terminate. strncpy
    // semantics for the tail (zero-fill up to destsize - 1) as the CRT strncpy it wraps. A NULL src faults (callers
    // pass the tolstring result unchecked, as retail).
    static void I_strncpyz(uint dest, ReadOnlySpan<byte> src, int destsize)
    {
        var m = M;
        int n = destsize - 1;
        for (int i = 0; i < n; ++i)
            m.W8(dest + (uint)i, i < src.Length ? src[i] : (byte)0);
        m.W8(dest + (uint)n, 0);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00968bd0: LUI::LUI_LuaCall_UnregisterOpenedMenu (retail name, prototype 82904c90). Finds the record by name
    // (I_strcmp), then handle generation, then handle index, and zeroes its 0x24 bytes.
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_UnregisterOpenedMenu(uint L)
    {
        var m = M;
        uint b = L_stackBase(L);
        uint handle = b < L_top(L) ? LUI_ObjPointer(b) : 0;
        uint name = b + 8 < L_top(L) ? hks_tolstring(L, b + 8, out _) : 0;
        int i = 0;
        while (I_strcmp(name, LUI_openedMenuData(i) + HL.LUIOpenedMenuData.name) != 0
               || m.U16(handle + 2) != m.U16(LUI_openedMenuData(i) + HL.LUIOpenedMenuData.handleGeneration)
               || m.U16(handle) != m.U16(LUI_openedMenuData(i) + HL.LUIOpenedMenuData.handleIndex))
        {
            i++;
            if (i * 0x24 > 0x23f)
            {
                LUI_Interface_HKSLog("LUI WARNING: Tried to unregister menu but it was not found: %s.\n"u8, HksPrintfArg.CStr(name));
                return 0;
            }
        }
        m.Fill(LUI_openedMenuData(i), 0, 0x24);
        return 0;
    }

    // I_strcmp(s0, s1) (t6mp's qcommon helper: I_strncmp(s0, s1, 0x7fffffff), 0 when equal). Both strings are in VM
    // memory; a NULL string faults.
    static int I_strcmp(uint s0, uint s1)
    {
        var a = M.CString(s0);
        var b = M.CString(s1);
        return a.SequenceCompareTo(b);
    }

    // ===========================================================================
    // Geometry
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 0096a6a0: ProjectRootCoordinate(rootName, x, y) -> (x, y), or nothing when the ray is parallel to the UI
    // plane. Read from the disassembly (the decompile's locals overlap):
    //   ud = LUI_GetRootUserData(name); a = 2x / ud->unitsX; b = -(2y / ud->unitsY);
    //   c = root centre ((right + left) / 2, (bottom + top) / 2);
    //   W0 = M * (c, 0, 1), W1 = M * (c, 1, 1)  (M = matrixStack[matrixDepth]);
    //   D = normalize(W1 - W0);
    //   R0 = ud->inverse * (a, b, 1, 1) / w, R1 = ud->inverse * (a, b, -1, 1) / w;
    //   E = normalize(R1 - R0); F = W0 - R0;
    //   d = dot(E, D) (x87); |d| < 0.001 -> return 0;
    //   t = dot(F, D) / (float)d; X = E * t + R0 (x87, stored as floats);
    //   return inverse(M) * (X, 1)  (x, y). The inverse's result is not checked.
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_ProjectRootCoordinate(uint L)
    {
        var m = M;
        uint name = L_stackBase(L) < L_top(L) ? hks_tolstring(L, L_stackBase(L), out _) : 0;
        uint ud = LUI_GetRootUserData(L, CStr(name));
        Span<float> p0 = stackalloc float[4];
        Span<float> p1 = stackalloc float[4];
        Span<float> q0 = stackalloc float[4];
        Span<float> q1 = stackalloc float[4];
        Span<float> w0 = stackalloc float[4];
        Span<float> w1 = stackalloc float[4];
        Span<float> r0 = stackalloc float[4];
        Span<float> r1 = stackalloc float[4];
        Span<float> d = stackalloc float[3];
        Span<float> e = stackalloc float[3];
        Span<float> f = stackalloc float[3];
        Span<float> x = stackalloc float[4];
        Span<float> @out = stackalloc float[4];
        Span<float> minv = stackalloc float[16];
        float udLeft = m.F32(ud + HL.RootUserData.left), udTop = m.F32(ud + HL.RootUserData.top);
        float udRight = m.F32(ud + HL.RootUserData.right), udBottom = m.F32(ud + HL.RootUserData.bottom);
        float a = LUI_ArgNumber(L, 2) * 2.0f / m.F32(ud + HL.RootUserData.unitsX);
        float b = -(LUI_ArgNumber(L, 3) * 2.0f / m.F32(ud + HL.RootUserData.unitsY));
        p0[0] = (udRight + udLeft) * 0.5f;
        p0[1] = (udBottom + udTop) * 0.5f;
        p0[2] = 0.0f;
        p0[3] = 1.0f;
        p1[0] = (udRight + udLeft) * 0.5f;
        p1[1] = (udBottom + udTop) * 0.5f;
        p1[2] = 1.0f;
        p1[3] = 1.0f;
        q0[0] = a;
        q0[1] = b;
        q0[2] = 1.0f;
        q0[3] = 1.0f;
        q1[0] = a;
        q1[1] = b;
        q1[2] = -1.0f;
        q1[3] = 1.0f;
        LUI_Matrix_MultiplyVector(Mat(LUI_matrixStack(LUI_matrixDepth)), p0, w0);
        LUI_Matrix_MultiplyVector(Mat(LUI_matrixStack(LUI_matrixDepth)), p1, w1);
        d[0] = w1[0] - w0[0];
        d[1] = w1[1] - w0[1];
        d[2] = w1[2] - w0[2];
        LUI_Vector_NormalizeInPlace(ref d[0], ref d[1], ref d[2]);
        LUI_Matrix_MultiplyVector(Mat(ud + HL.RootUserData.inverse), q0, r0);
        float s = 1.0f / r0[3];
        r0[0] = s * r0[0];
        r0[1] = s * r0[1];
        r0[2] = s * r0[2];
        r0[3] = s * r0[3];
        LUI_Matrix_MultiplyVector(Mat(ud + HL.RootUserData.inverse), q1, r1);
        s = 1.0f / r1[3];
        r1[0] = s * r1[0];
        r1[1] = s * r1[1];
        r1[2] = s * r1[2];
        r1[3] = s * r1[3];
        e[0] = r1[0] - r0[0];
        e[1] = r1[1] - r0[1];
        e[2] = r1[2] - r0[2];
        LUI_Vector_NormalizeInPlace(ref e[0], ref e[1], ref e[2]);
        f[0] = w0[0] - r0[0];
        f[1] = w0[1] - r0[1];
        f[2] = w0[2] - r0[2];
        double dd = LUI_Vector3_DotProduct(e, d);
        float df = (float)dd;
        if ((double)0.001f > (dd < 0.0 ? -dd : dd))
            return 0;
        double t = LUI_Vector3_DotProduct(f, d) / (double)df;
        x[3] = 1.0f;
        x[0] = (float)((double)e[0] * t + (double)r0[0]);
        x[1] = (float)((double)e[1] * t + (double)r0[1]);
        x[2] = (float)(t * (double)e[2] + (double)r0[2]);
        LUI_Matrix_Invert(Mat(LUI_matrixStack(LUI_matrixDepth)), minv);
        LUI_Matrix_MultiplyVector(minv, x, @out);
        L_push(L, HksObject.Number(@out[0]));
        L_push(L, HksObject.Number(@out[1]));
        return 2;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0043f5f0: the text box of GetTextDimensions (descriptive). The width is R_TextWidth(localClientNum, text,
    // -1, font) (00733360, LUI part 2, including ^H/^I inline icon escape widths) scaled by height / font->pixelHeight;
    // a non-negative maxWidth replaces it. Always (0, height, width, 0).
    // ---------------------------------------------------------------------------
    public static void LUI_GetTextDimensions_desc(int localClientNum, ReadOnlySpan<byte> text, uint font, float height,
                                                  out float outLeft, out float outTop, out float outRight,
                                                  out float outBottom, float maxWidth)
    {
        float scale = height / (float)RequireAssets().ZoneI32(font + L.Font_s.pixelHeight);
        int width = R_TextWidthLocal_desc(localClientNum, text, -1, font);
        float w = (float)width * scale;
        if (0.0f > maxWidth)
        {
            outLeft = 0.0f;
            outTop = height;
            outRight = w;
            outBottom = 0.0f;
            return;
        }
        outLeft = 0.0f;
        outTop = height;
        outRight = maxWidth;
        outBottom = 0.0f;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00968e80: LUI::LUI_LuaCall_GetTextDimensions (retail name, prototype 82905678). (text, font, height [,
    // maxWidth]) -> 4 numbers. A nil font is a Lua error; the optional fourth argument defaults to -1 when absent or nil
    // (and reads 0 when the argument count says 4 but the slot is past top, unreachable). No stack check before the four
    // pushes, as in retail.
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_GetTextDimensions(uint L)
    {
        var m = M;
        uint text = L_stackBase(L) < L_top(L) ? hks_tolstring(L, L_stackBase(L), out _) : 0;
        uint fontArg = L_stackBase(L) + 8;
        if (fontArg < L_top(L) && (m.U32(fontArg) & 0xf) == HKS_TNIL)
        {
            hks_luaL_error(L, "GetTextDimensions called with a nil font!"u8);
            return 0;
        }
        uint font = fontArg < L_top(L) ? LUI_ObjPointer(fontArg) : 0;
        float height = LUI_ArgNumber(L, 3);
        float maxWidth = -1.0f;
        if (((L_top(L) - L_stackBase(L)) & ~7u) >= 0x20)
        {
            uint o = L_stackBase(L) + 24;
            if (o < L_top(L))
            {
                if ((m.U32(o) & 0xf) != HKS_TNIL)
                    maxWidth = hks_tonumber_obj(L, getobj(o));
            }
            else
            {
                maxWidth = 0.0f;
            }
        }
        var engine = RequireEngine();
        int localClientNum = engine.Com_ControllerIndex_GetLocalClientNum(engine.Com_ControllerIndexes_GetPrimary());
        LUI_GetTextDimensions_desc(localClientNum, CStr(text), font, height, out float b0, out float b1, out float b2,
                                   out float b3, maxWidth);
        L_push(L, HksObject.Number(b0));
        L_push(L, HksObject.Number(b1));
        L_push(L, HksObject.Number(b2));
        L_push(L, HksObject.Number(b3));
        return 4;
    }

    // ===========================================================================
    // Immediate drawing (Lua-facing wrappers; the draw bodies are LUI part 2's)
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 0096d420: DrawRectangle(element, 8 numbers [, material]) -> 0042dd00(element, n2..n9, material, L). The
    // material defaults to the white material (03426370) when fewer than 10 arguments are passed; with 10 it is the
    // tenth argument as a pointer (NULL for any other type).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_DrawRectangle(uint L)
    {
        uint material = LUI_CoD_whiteMaterial_desc;
        uint element = LUI_ToElement(L, 1);
        float f2 = LUI_ArgNumber(L, 2);
        float f3 = LUI_ArgNumber(L, 3);
        float f4 = LUI_ArgNumber(L, 4);
        float f5 = LUI_ArgNumber(L, 5);
        float f6 = LUI_ArgNumber(L, 6);
        float f7 = LUI_ArgNumber(L, 7);
        float f8 = LUI_ArgNumber(L, 8);
        float f9 = LUI_ArgNumber(L, 9);
        if (((L_top(L) - L_stackBase(L)) & ~7u) >= 0x50)
        {
            uint o = L_stackBase(L) + 9 * 8;
            material = o < L_top(L) ? LUI_ObjPointer(o) : 0;
        }
        LUI_DrawRectangle_desc(element, f2, f3, f4, f5, f6, f7, f8, f9, material, L);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096d610: DrawText(element, 6 numbers, text, font, n10 [, n11 [, n12]]) -> 005ceb00(-1, element, n2..n7,
    // text, font, n10, n11, i12, L). n11 defaults to -1.0 and i12 to 1 when the argument is absent or nil; i12 is the
    // number truncated to int (_ftol2 on the x87 value, 00a74ee0); an argument counted but past top reads 0
    // (unreachable).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_DrawText(uint L)
    {
        var m = M;
        uint element = LUI_ToElement(L, 1);
        float f2 = LUI_ArgNumber(L, 2);
        float f3 = LUI_ArgNumber(L, 3);
        float f4 = LUI_ArgNumber(L, 4);
        float f5 = LUI_ArgNumber(L, 5);
        float f6 = LUI_ArgNumber(L, 6);
        float f7 = LUI_ArgNumber(L, 7);
        uint o = LUI_ArgObj(L, 8);
        uint text = o != 0 ? hks_tolstring(L, o, out _) : 0;
        float f11 = -1.0f;
        int i12 = 1;
        o = LUI_ArgObj(L, 9);
        uint font = o != 0 ? LUI_ObjPointer(o) : 0;
        float f10 = LUI_ArgNumber(L, 10);
        int nargs = (int)((L_top(L) - L_stackBase(L)) / 8);
        if (nargs >= 0xb)
        {
            o = L_stackBase(L) + 10 * 8;
            if (!(o < L_top(L) && (m.U32(o) & 0xf) == HKS_TNIL))
            {
                f11 = o < L_top(L) ? hks_tonumber_obj(L, getobj(o)) : 0.0f;
                if (nargs >= 0xc)
                {
                    o = L_stackBase(L) + 11 * 8;
                    if (!(o < L_top(L) && (m.U32(o) & 0xf) == HKS_TNIL))
                        i12 = o < L_top(L) ? LUI_ftol2(hks_tonumber_obj(L, getobj(o))) : 0;
                }
            }
        }
        LUI_DrawText_desc(-1, element, f2, f3, f4, f5, f6, f7, CStr(text), font, f10, f11, i12, L);
        return 0;
    }

    // ===========================================================================
    // Stencil
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 00968cb0: LUI::LUI_UseStencil (retail name, prototype 82904e60; L in EAX, the bool on the stack). Enabling
    // pushes a stencil level (at most 32) with a fresh serial; disabling pops one, restores the popped level's serial
    // into the new top level, and re-emits the scissor of the new top level (or disables scissoring at level 0) when
    // the renderer supports it.
    // RETAIL DIFFERENCE NOT REPRODUCED (as in the reference): on underflow retail writes stencilRects[-1].serial
    // (03270748, the last word of the VM's compiler-settings defaults block 03270738, not part of LUI_stacks) before
    // the check; that write is skipped here.
    // ---------------------------------------------------------------------------
    public static void LUI_UseStencil(uint L, bool enable)
    {
        var m = M;
        if (enable)
            LUI_stencilEnabled = 1;
        else if (LUI_stencilDepth == 1)
            LUI_stencilEnabled = 0;
        R_SetLUIStencil_desc(enable);
        int depth;
        if (enable)
        {
            LUI_stencilSerial = LUI_stencilSerial + 1;
            depth = LUI_stencilDepth + 1;
            LUI_stencilDepth = depth;
            if (depth > 0x20)
            {
                hks_luaL_error(L, "MAX_STENCIL_DEPTHS reached while rendering UI!"u8);
                return;
            }
            m.W32(LUI_stencilRect(depth) + HL.LUIStencilRect.serial, LUI_stencilSerial);
            m.W8(LUI_stencilRect(depth) + HL.LUIStencilRect.transformed, 0);
            return;
        }
        depth = LUI_stencilDepth - 1;
        LUI_stencilDepth = depth;
        if (depth >= 0)
            m.W32(LUI_stencilRect(depth) + HL.LUIStencilRect.serial, m.I32(LUI_stencilRect(depth + 1) + HL.LUIStencilRect.serial));
        if (depth < 0)
        {
            LUI_stencilDepth = 0;
            hks_luaL_error(L, "Stencil ref count went below 0!"u8);
            return;
        }
        if (!R_LUIScissorAvailable_desc())
            return;
        if (LUI_stencilDepth == 0)
        {
            R_AddLUIScissorCmd_desc(false, 0, 0, 0, 0);
            return;
        }
        uint r = LUI_stencilRect(LUI_stencilDepth);
        float x0 = m.F32(r + HL.LUIStencilRect.x0), y0 = m.F32(r + HL.LUIStencilRect.y0);
        float x1 = m.F32(r + HL.LUIStencilRect.x1), y1 = m.F32(r + HL.LUIStencilRect.y1);
        if (x1 > x0 && y1 > y0)
            R_AddLUIScissorCmd_desc(true, hks_ftoi_trunc(x0), hks_ftoi_trunc(y0), hks_ftoi_trunc(x1), hks_ftoi_trunc(y1));
    }

    // t6mp 00968e30: UseStencil(enable): Lua truthiness of the first argument.
    public static int LUI_LuaCall_UseStencil(uint L)
    {
        uint o = L_stackBase(L);
        if (o < L_top(L) && LUI_ObjTruthy(o))
        {
            LUI_UseStencil(L, true);
            return 0;
        }
        LUI_UseStencil(L, false);
        return 0;
    }

    // ===========================================================================
    // Element construction and the two __gc handlers
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 0096a1b0: LUI::LUI_LuaCall_ConstructLUIElement (retail name, prototype 8290d078). Allocates a pool element
    // (the {index, generation} userdata is pushed by the pool), registers it in the weak table, initialises the fields,
    // then builds the element's field table {m_references = {}, m_animationStates = {}, m_eventHandlers = {}} and a
    // metatable {__gc, __index = fields, __newindex = fields} and sets it on the userdata. When the userdata slot is
    // below base (never, in practice) retail pops only the metatable and returns the field table instead; kept.
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_ConstructLUIElement(uint L)
    {
        LUI_elementCount = LUI_elementCount + 1;
        uint e = LUI_AllocElement_desc(L);
        var m = M;
        m.Fill(e, 0, 0x148);
        LUI_RegisterElementUserData_desc(L, e);
        m.W32(e + HL.LUIElement.ref10c, LUA_NOREF);
        m.W32(e + HL.LUIElement.ref108, LUA_NOREF);
        m.W32(e + HL.LUIElement.ref0fc, LUA_NOREF);
        m.W32(e + HL.LUIElement.quadCacheRef, LUA_NOREF);
        m.W32(e + HL.LUIElement.material, LUI_CoD_whiteMaterial_desc);
        m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) | 0xf0c0);
        m.WF32(e + HL.LUIElement.left, 0.0f);
        m.WF32(e + HL.LUIElement.top, 0.0f);
        m.WF32(e + HL.LUIElement.right, 0.0f);
        m.WF32(e + HL.LUIElement.bottom, 0.0f);
        m.W32(e + HL.LUIElement.flags2, m.U32(e + HL.LUIElement.flags2) & 0xfffffff0u);
        m.W32(e + HL.LUIElement.font, LUI_CoD_defaultFont_desc);
        m.W32(e + HL.LUIElement.raw010, -1);
        m.WF32(e + HL.LUIElement.red, 1.0f);
        m.WF32(e + HL.LUIElement.green, 1.0f);
        m.WF32(e + HL.LUIElement.blue, 1.0f);
        m.WF32(e + HL.LUIElement.alpha, 1.0f);
        hks_createtable(L, 0, 3);
        L_push(L, hksi_obj_newlstringhashed_desc(L, "m_references"u8, 0xe2acc635));
        hks_createtable(L, 0, 0);
        LUI_RawsetTop3(L);
        L_settop(L, L_top(L) - 16);
        L_push(L, hksi_obj_newlstringhashed_desc(L, "m_animationStates"u8, 0xf6768ac0));
        hks_createtable(L, 0, 1);
        LUI_RawsetTop3(L);
        L_settop(L, L_top(L) - 16);
        L_push(L, hksi_obj_newlstringhashed_desc(L, "m_eventHandlers"u8, 0x34180026));
        hks_createtable(L, 0, 0);
        LUI_RawsetTop3(L);
        L_settop(L, L_top(L) - 16);
        hks_createtable(L, 0, 3);
        hks_luaL_register(L, null, s_elementMetaMethods);
        L_push(L, hksi_obj_newlstringhashed_desc(L, "__index"u8, 0xf6fa1f49));
        L_push(L, getobj(L_top(L) - 24));
        LUI_RawsetTop3(L);
        L_settop(L, L_top(L) - 16);
        L_push(L, hksi_obj_newlstringhashed_desc(L, "__newindex"u8, 0x0b62369c));
        L_push(L, getobj(L_top(L) - 24));
        LUI_RawsetTop3(L);
        L_settop(L, L_top(L) - 16);
        if (L_stackBase(L) <= L_top(L) - 24)
        {
            hks_setmetatable(L, getobj(L_top(L) - 24), getobj(L_top(L) - 8));
            L_settop(L, L_top(L) - 8);
            L_settop(L, L_top(L) - 8);
            return 1;
        }
        L_settop(L, L_top(L) - 8);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096d2d0: LUI::LUI_LuaCall_LUIElement_GC (retail name, prototype 8290ef20: the same unref sequence, weak[element]
    // = nil, then LUIPool::Free; t6mp adds the extra-pool free and the counter).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_GC(uint L)
    {
        LUI_elementCount = LUI_elementCount - 1;
        if (LUI_initialized == 0)
            return 0;
        var m = M;
        uint e = LUI_ToElement(L, 1);
        uint prev = m.U32(e + HL.LUIElement.prevAnimationState);
        if (prev != 0)
        {
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, m.I32(prev + HL.LUIAnimationState.registryRef));
            m.W32(e + HL.LUIElement.prevAnimationState, 0u);
        }
        uint current = m.U32(e + HL.LUIElement.currentAnimationState);
        if (current != 0)
        {
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, m.I32(current + HL.LUIAnimationState.registryRef));
            m.W32(e + HL.LUIElement.currentAnimationState, 0u);
        }
        if (m.I32(e + HL.LUIElement.ref108) != LUA_NOREF)
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, m.I32(e + HL.LUIElement.ref108));
        if (m.I32(e + HL.LUIElement.ref0fc) != LUA_NOREF)
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, m.I32(e + HL.LUIElement.ref0fc));
        if (m.I32(e + HL.LUIElement.quadCacheRef) != LUA_NOREF)
        {
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, m.I32(e + HL.LUIElement.quadCacheRef));
            m.W32(e + HL.LUIElement.quadCacheRef, LUA_NOREF);
            m.W32(e + HL.LUIElement.quadCache, 0u);
        }
        // weak[lightuserdata(e)] = nil (005a3f50 rawgeti, then settable 0045f060).
        uint top = L_top(L);
        uint registry = m.U32(L_G(L) + HL.global_State.registry + 4);
        setobj(top, hksH_getint(registry, (uint)LUI_weakRefTable));
        setobj(top + 8, HksObject.Of(HKS_TLIGHTUSERDATA, e));
        setobj(top + 16, HksObject.Nil);
        L_settop(L, top + 24);
        hks_settable(L, getobj(top), getobj(top + 8), getobj(top + 16));
        L_settop(L, L_top(L) - 16);
        L_settop(L, L_top(L) - 8);
        m.W32(e + HL.LUIElement.ref10c, LUA_NOREF);
        if (!LUIPool_Element_Free(T6_LUI_elementPool, e) && LUI_extraElementPool != 0)
            LUIPool_Element_Free(LUI_extraElementPool, e);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096d280: LUI::LUI_LuaCall_AnimationState_GC (retail name, prototype 8290eeb0; t6mp adds the extra-pool
    // free).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_AnimationState_GC(uint L)
    {
        LUI_animationStateCount = LUI_animationStateCount - 1;
        if (LUI_initialized == 0)
            return 0;
        uint state = LUI_ToAnimationState_desc(L, 1);
        if (!LUIPool_AnimationState_Free(T6_LUI_animationStatePool, state) && LUI_extraAnimationStatePool != 0)
            LUIPool_AnimationState_FreeExtra(LUI_extraAnimationStatePool, state);
        return 0;
    }
}
