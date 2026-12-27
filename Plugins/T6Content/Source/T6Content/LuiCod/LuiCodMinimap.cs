namespace T6.Content.LuiCod;

// ============================================================================
// t6mp 004959f0 (descriptive CG_ParseMinimap_desc; called at the cgame's init 00610e16 and when the configstring
// changes 007d08ce): the compass map from the configstring 0x423 (CS_MINIMAP: "<material> <ulx> <uly> <lrx> <lry>",
// the gametype scripts' setminimap): cg->compassMapMaterial (+0x69844) = Material_RegisterHandle(token 1, 7, 1, -1)
// (00734000: "" gives the default material), compassMapScrambledMaterial (+0x69848) = Material_RegisterHandle(va(
// "%s_scrambled", token 1)), compassMapUpperLeft (+0x6984c / +0x69850) = atof(tokens 2, 3), and the world size from
// the lower right (tokens 4, 5) along compassNorth (+0x6983c): size.x = dy * -north.x + dx * north.y, size.y = dy *
// -north.y + dx * -north.x (SSE single precision), each 1000.0 (00c163dc) when it is 0.
// The configstring is the client's cls.gameState entry (GHudConfigstrings.cs): "" while the server never set a minimap
// (reported once), whose tokens are "" (Com_Parse of an empty string).
// ============================================================================
internal static partial class LuiCod
{
    // ============================================================================
    // t6mp 006832e0 (descriptive CG_NorthDirectionChanged_desc; called by the configstring dispatch for 0x422 007d08b9 and
    // by the gamestate pass 00610e10, right before that pass's own CG_ParseMinimap): CS_NORTHYAW (0x422, the server's
    // SP_worldspawn "northyaw", "0" without one). yaw = atof(configstring) (00a749b5, a double on the x87 stack);
    // cg->compassNorthYaw (+0x69838) = (float)yaw (fst dword); the radians are yaw * pi/180 (fmul dword 00c2a258, the
    // float 0x3c8efa35) stored as a float (fstp dword), then fsincos: cg->compassNorth (+0x6983c) = cos, (+0x69840) =
    // sin, each stored as a float. The function ends in a tail jump to CG_ParseMinimap (0068333b: jmp 004959f0), which
    // derives the minimap's world size along the new north.
    // ============================================================================
    public static void CG_NorthDirectionChanged_desc()
    {
        var cg = LuiCodEngine.Current.cgArray ?? throw new T6.Content.Hks.HksTrapException(0x006832ee, "CG_NorthDirectionChanged: cgArray is NULL");
        double yaw = T6.Content.Gsc.GscCrt.atof(LuiCodEngine.Current.gameState.Get(0x422));   // 006832f5: atof
        cg.compassNorthYaw = (float)yaw;                                                        // 006832fa: fst dword [esi + 0x69838]
        float radians = (float)(yaw * (double)BitConverter.Int32BitsToSingle(0x3c8efa35));      // 00683300: fmul dword 00c2a258; fstp dword
        cg.compassNorth[0] = (float)Math.Cos(radians);                                          // 00683327: fsincos; fstp [north + 0]
        cg.compassNorth[1] = (float)Math.Sin(radians);                                          // 00683333: fstp [north + 4]
        CG_ParseMinimap_desc();                                                                 // 0068333b: jmp 004959f0
    }

    public static void CG_ParseMinimap_desc()
    {
        var cg = LuiCodEngine.Current.cgArray ?? throw new T6.Content.Hks.HksTrapException(0x004959ff, "CG_ParseMinimap: cgArray is NULL");
        // 004959fa: the configstring (63c1d0) tokenized with Com_Parse (006797a0), token by token.
        byte[] configstring = [.. LuiCodEngine.Current.gameState.Get(0x423), 0];
        if (configstring.Length == 1)
            LuiCodSeam.Print("T6 cgame: CG_ParseMinimap (004959f0) reads the configstring CS_MINIMAP (0x423), which the server did not set: the minimap is the default material over an unset map area\n");
        var text = new BgCharPtr(configstring, 0);
        byte[] material = BgParse.Com_Parse(ref text).Token.ToArray();
        cg.compassMapMaterial = Lui.Lui.LUI_Material_RegisterHandle_desc(material);
        cg.compassMapScrambledMaterial = Lui.Lui.LUI_Material_RegisterHandle_desc([.. material, .. "_scrambled"u8.ToArray()]);
        cg.compassMapUpperLeft[0] = (float)T6.Content.Gsc.GscCrt.atof(BgParse.Com_Parse(ref text).Token);   // atof (00a749b5), through the x87 stack
        cg.compassMapUpperLeft[1] = (float)T6.Content.Gsc.GscCrt.atof(BgParse.Com_Parse(ref text).Token);
        float lowerRightX = (float)T6.Content.Gsc.GscCrt.atof(BgParse.Com_Parse(ref text).Token);
        float lowerRightY = (float)T6.Content.Gsc.GscCrt.atof(BgParse.Com_Parse(ref text).Token);
        float nx = cg.compassNorth[0], ny = cg.compassNorth[1];
        float dy = lowerRightY - cg.compassMapUpperLeft[1];
        float dx = lowerRightX - cg.compassMapUpperLeft[0];
        float sizeX = dy * -nx + dx * ny;
        float sizeY = dy * -ny + dx * -nx;
        cg.compassMapWorldSize[0] = sizeX == 0.0f ? 1000.0f : sizeX;
        cg.compassMapWorldSize[1] = sizeY == 0.0f ? 1000.0f : sizeY;
    }
}
