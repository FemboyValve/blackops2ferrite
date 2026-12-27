namespace T6.Content.Loader;

// db_load.obj source_part05.cpp: Load_* functions (server addresses). Mark_* functions are not transcribed.
// Load_XString / Load_XStringArray (also in this part) live in DbLoad.Client.cs.
internal sealed partial class DbLoad
{
    // ===== 0051f710: Load_WeaponAttachmentUnique =====
    void Load_WeaponAttachmentUnique()
    {
        if (!Load_Stream(true, varWeaponAttachmentUnique, L.WeaponAttachmentUnique.Size))
            return;
        DB_PushStreamPos(5);
        void Str(int offset)
        {
            varXString = varWeaponAttachmentUnique + (uint)offset;
            Load_XString();
        }
        void Model(int offset)
        {
            varXModelPtr = varWeaponAttachmentUnique + (uint)offset;
            Load_XModelPtr();
        }
        Str(L.WeaponAttachmentUnique.szInternalName);
        Str(L.WeaponAttachmentUnique.szAltWeaponName);
        Str(L.WeaponAttachmentUnique.szDualWieldWeaponName);
        uint unique = varWeaponAttachmentUnique;
        uint hideTags = U32(unique + L.WeaponAttachmentUnique.hideTags);
        if (hideTags != 0)
        {
            if (hideTags == 0xffffffff)
            {
                varScriptString = (g_streamPos + 1) & 0xfffffffe;
                W32(varWeaponAttachmentUnique + L.WeaponAttachmentUnique.hideTags, varScriptString);
                g_streamPos = varScriptString;
                Load_ScriptStringArray(true, 0x20);
                unique = varWeaponAttachmentUnique;
            }
            else
            {
                W32(varWeaponAttachmentUnique + L.WeaponAttachmentUnique.hideTags, DB_ConvertOffsetToPointer(hideTags));
            }
        }
        varXModelPtr = unique + L.WeaponAttachmentUnique.viewModel;
        Load_XModelPtr();
        Model(L.WeaponAttachmentUnique.viewModelAdditional);
        Model(L.WeaponAttachmentUnique.viewModelADS);
        Model(L.WeaponAttachmentUnique.worldModel);
        Model(L.WeaponAttachmentUnique.worldModelAdditional);
        Str(L.WeaponAttachmentUnique.viewModelTag);
        Str(L.WeaponAttachmentUnique.worldModelTag);
        varWeaponCamoPtr = varWeaponAttachmentUnique + L.WeaponAttachmentUnique.weaponCamo;
        Load_WeaponCamoPtr();
        varMaterialHandle = varWeaponAttachmentUnique + L.WeaponAttachmentUnique.overlayMaterial;
        Load_MaterialHandle(false);
        varMaterialHandle = varWeaponAttachmentUnique + L.WeaponAttachmentUnique.overlayMaterialLowRes;
        Load_MaterialHandle(false);
        unique = varWeaponAttachmentUnique;
        uint xanims = U32(unique + L.WeaponAttachmentUnique.szXAnims);
        if (xanims != 0)
        {
            if (xanims == 0xffffffff)
            {
                varXString = (g_streamPos + 3) & 0xfffffffc;
                W32(varWeaponAttachmentUnique + L.WeaponAttachmentUnique.szXAnims, varXString);
                g_streamPos = varXString;
                Load_XStringArray(true, 0x58);
                unique = varWeaponAttachmentUnique;
            }
            else
            {
                W32(varWeaponAttachmentUnique + L.WeaponAttachmentUnique.szXAnims, DB_ConvertOffsetToPointer(xanims));
            }
        }
        uint multipliers = U32(unique + L.WeaponAttachmentUnique.locationDamageMultipliers);
        if (multipliers != 0)
        {
            if (multipliers == 0xffffffff)
            {
                varfloat = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varfloat;
                W32(unique + L.WeaponAttachmentUnique.locationDamageMultipliers, varfloat);
                Load_Stream(true, varfloat, 0x54);
                unique = varWeaponAttachmentUnique;
            }
            else
            {
                W32(unique + L.WeaponAttachmentUnique.locationDamageMultipliers, DB_ConvertOffsetToPointer(multipliers));
            }
        }
        varXString = unique + L.WeaponAttachmentUnique.fireSound;
        Load_XString();
        Str(L.WeaponAttachmentUnique.fireSoundPlayer);
        Str(L.WeaponAttachmentUnique.fireLoopSound);
        Str(L.WeaponAttachmentUnique.fireLoopSoundPlayer);
        Str(L.WeaponAttachmentUnique.fireLoopEndSound);
        Str(L.WeaponAttachmentUnique.fireLoopEndSoundPlayer);
        Str(L.WeaponAttachmentUnique.fireStartSound);
        Str(L.WeaponAttachmentUnique.fireStopSound);
        Str(L.WeaponAttachmentUnique.fireStartSoundPlayer);
        Str(L.WeaponAttachmentUnique.fireStopSoundPlayer);
        Str(L.WeaponAttachmentUnique.fireLastSound);
        Str(L.WeaponAttachmentUnique.fireLastSoundPlayer);
        Str(L.WeaponAttachmentUnique.fireKillcamSound);
        Str(L.WeaponAttachmentUnique.fireKillcamSoundPlayer);
        varFxEffectDefHandle = varWeaponAttachmentUnique + L.WeaponAttachmentUnique.viewFlashEffect;
        Load_FxEffectDefHandle();
        varFxEffectDefHandle = varWeaponAttachmentUnique + L.WeaponAttachmentUnique.worldFlashEffect;
        Load_FxEffectDefHandle();
        varTracerDefPtr = varWeaponAttachmentUnique + L.WeaponAttachmentUnique.tracerType;
        Load_TracerDefPtr();
        varTracerDefPtr = varWeaponAttachmentUnique + L.WeaponAttachmentUnique.enemyTracerType;
        Load_TracerDefPtr();
        DB_PopStreamPos();
    }

    // ===== 0051fb60: Load_WeaponAttachmentUniquePtr =====
    void Load_WeaponAttachmentUniquePtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varWeaponAttachmentUniquePtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varWeaponAttachmentUniquePtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varWeaponAttachmentUnique = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varWeaponAttachmentUnique;
            W32(varWeaponAttachmentUniquePtr, varWeaponAttachmentUnique);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_WeaponAttachmentUnique();
            uint slot = varWeaponAttachmentUniquePtr;
            W32(slot, DB_AddXAsset(XAssetType.AttachmentUnique, U32(varWeaponAttachmentUniquePtr)));
            if (inserted != 0)
                W32(inserted, U32(varWeaponAttachmentUniquePtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051fc10: Load_WeaponAttachmentUniquePtrArray =====
    void Load_WeaponAttachmentUniquePtrArray()
    {
        if (!Load_Stream(true, varWeaponAttachmentUniquePtr, 0x17c))
            return;
        uint slot = varWeaponAttachmentUniquePtr;
        for (int i = 0x5f; i != 0; --i, slot += 4)
        {
            varWeaponAttachmentUniquePtr = slot;
            Load_WeaponAttachmentUniquePtr();
        }
    }

    // ===== 0051f0f0: Load_WeaponCamo =====
    // Retail's case 1/2 zeroes all seven members, i.e. the whole 0x1c-byte struct, as Load_Stream does.
    void Load_WeaponCamo()
    {
        if (!Load_Stream(true, varWeaponCamo, L.WeaponCamo.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varWeaponCamo + L.WeaponCamo.name;
        Load_XString();
        varGfxImagePtr = varWeaponCamo + L.WeaponCamo.solidBaseImage;
        Load_GfxImagePtr();
        varGfxImagePtr = varWeaponCamo + L.WeaponCamo.patternBaseImage;
        Load_GfxImagePtr();
        uint camo = varWeaponCamo;
        if (U32(camo + L.WeaponCamo.camoSets) != 0)
        {
            varWeaponCamoSet = (g_streamPos + 3) & 0xfffffffc;
            W32(camo + L.WeaponCamo.camoSets, varWeaponCamoSet);
            g_streamPos = varWeaponCamoSet;
            Load_WeaponCamoSetArray(I32(camo + L.WeaponCamo.numCamoSets));
        }
        camo = varWeaponCamo;
        if (U32(camo + L.WeaponCamo.camoMaterials) != 0)
        {
            varWeaponCamoMaterialSet = (g_streamPos + 3) & 0xfffffffc;
            W32(camo + L.WeaponCamo.camoMaterials, varWeaponCamoMaterialSet);
            g_streamPos = varWeaponCamoMaterialSet;
            Load_WeaponCamoMaterialSetArray(I32(camo + L.WeaponCamo.numCamoMaterials));
        }
        DB_PopStreamPos();
    }

    // ===== 0051efc0: Load_WeaponCamoMaterial =====
    // Retail sizes BOTH arrays by numBaseMaterials (camoMaterials too); transcribed as-is.
    void Load_WeaponCamoMaterial()
    {
        uint material = varWeaponCamoMaterial;
        if (U32(material + L.WeaponCamoMaterial.baseMaterials) != 0)
        {
            varMaterialHandle = (g_streamPos + 3) & 0xfffffffc;
            W32(material + L.WeaponCamoMaterial.baseMaterials, varMaterialHandle);
            g_streamPos = varMaterialHandle;
            Load_MaterialHandleArray(true, U16(material + L.WeaponCamoMaterial.numBaseMaterials));
        }
        material = varWeaponCamoMaterial;
        if (U32(material + L.WeaponCamoMaterial.camoMaterials) != 0)
        {
            varMaterialHandle = (g_streamPos + 3) & 0xfffffffc;
            W32(material + L.WeaponCamoMaterial.camoMaterials, varMaterialHandle);
            g_streamPos = varMaterialHandle;
            Load_MaterialHandleArray(true, U16(material + L.WeaponCamoMaterial.numBaseMaterials));
        }
    }

    // ===== 0051f030: Load_WeaponCamoMaterialArray =====
    void Load_WeaponCamoMaterialArray(int count)
    {
        if (!Load_Stream(true, varWeaponCamoMaterial, count * L.WeaponCamoMaterial.Size))
            return;
        uint material = varWeaponCamoMaterial;
        for (; count > 0; --count, material += L.WeaponCamoMaterial.Size)
        {
            varWeaponCamoMaterial = material;
            Load_WeaponCamoMaterial();
        }
    }

    // ===== 0051f080: Load_WeaponCamoMaterialSetArray =====
    void Load_WeaponCamoMaterialSetArray(int count)
    {
        if (!Load_Stream(true, varWeaponCamoMaterialSet, count * L.WeaponCamoMaterialSet.Size))
            return;
        uint set = varWeaponCamoMaterialSet;
        for (; count > 0; --count, set += L.WeaponCamoMaterialSet.Size)
        {
            varWeaponCamoMaterialSet = set;
            if (U32(set + L.WeaponCamoMaterialSet.materials) != 0)
            {
                varWeaponCamoMaterial = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varWeaponCamoMaterial;
                W32(set + L.WeaponCamoMaterialSet.materials, varWeaponCamoMaterial);
                Load_WeaponCamoMaterialArray(I32(set + L.WeaponCamoMaterialSet.numMaterials));
            }
        }
    }

    // ===== 0051f240: Load_WeaponCamoPtr =====
    void Load_WeaponCamoPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varWeaponCamoPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varWeaponCamoPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varWeaponCamo = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varWeaponCamo;
            W32(varWeaponCamoPtr, varWeaponCamo);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_WeaponCamo();
            uint slot = varWeaponCamoPtr;
            W32(slot, DB_AddXAsset(XAssetType.WeaponCamo, U32(varWeaponCamoPtr)));
            if (inserted != 0)
                W32(inserted, U32(varWeaponCamoPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051ef60: Load_WeaponCamoSetArray =====
    void Load_WeaponCamoSetArray(int count)
    {
        if (!Load_Stream(true, varWeaponCamoSet, count * L.WeaponCamoSet.Size))
            return;
        uint set = varWeaponCamoSet;
        for (; count > 0; --count, set += L.WeaponCamoSet.Size)
        {
            varWeaponCamoSet = set;
            varGfxImagePtr = set + L.WeaponCamoSet.solidCamoImage;
            Load_GfxImagePtr();
            varGfxImagePtr = varWeaponCamoSet + L.WeaponCamoSet.patternCamoImage;
            Load_GfxImagePtr();
        }
    }

    // ===== 005200e0: Load_WeaponDef =====
    // Unlike its siblings, retail does not push stream 5 here (the caller Load_WeaponVariantDef already has).
    void Load_WeaponDef()
    {
        if (!Load_Stream(true, varWeaponDef, L.WeaponDef.Size))
            return;
        void Str(int offset)
        {
            varXString = varWeaponDef + (uint)offset;
            Load_XString();
        }
        void Model(int offset)
        {
            varXModelPtr = varWeaponDef + (uint)offset;
            Load_XModelPtr();
        }
        void Fx(int offset)
        {
            varFxEffectDefHandle = varWeaponDef + (uint)offset;
            Load_FxEffectDefHandle();
        }
        void Mat(int offset)
        {
            varMaterialHandle = varWeaponDef + (uint)offset;
            Load_MaterialHandle(false);
        }
        // XModel*[16] inline array (gunXModel / worldModel).
        void ModelArray16(int offset)
        {
            uint value = U32(varWeaponDef + (uint)offset);
            if (value == 0)
                return;
            if (value == 0xffffffff)
            {
                varXModelPtr = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varXModelPtr;
                W32(varWeaponDef + (uint)offset, varXModelPtr);
                if (Load_Stream(true, varXModelPtr, 0x40))
                {
                    uint slot = varXModelPtr;
                    for (int i = 0x10; i != 0; --i, slot += 4)
                    {
                        varXModelPtr = slot;
                        Load_XModelPtr();
                    }
                }
            }
            else
            {
                W32(varWeaponDef + (uint)offset, DB_ConvertOffsetToPointer(value));
            }
        }
        void ScriptStrings20(int offset)
        {
            uint value = U32(varWeaponDef + (uint)offset);
            if (value == 0)
                return;
            if (value == 0xffffffff)
            {
                varScriptString = (g_streamPos + 1) & 0xfffffffe;
                W32(varWeaponDef + (uint)offset, varScriptString);
                g_streamPos = varScriptString;
                Load_ScriptStringArray(true, 0x14);
            }
            else
            {
                W32(varWeaponDef + (uint)offset, DB_ConvertOffsetToPointer(value));
            }
        }
        void Floats(int offset, int size)
        {
            uint value = U32(varWeaponDef + (uint)offset);
            if (value == 0)
                return;
            if (value == 0xffffffff)
            {
                varfloat = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varfloat;
                W32(varWeaponDef + (uint)offset, varfloat);
                Load_Stream(true, varfloat, size);
            }
            else
            {
                W32(varWeaponDef + (uint)offset, DB_ConvertOffsetToPointer(value));
            }
        }
        // vec2_t knots[index], sized by accuracyGraphKnotCount[index] (for the original knots as well).
        void Knots(int offset, int index)
        {
            uint field = varWeaponDef + (uint)offset + (uint)(index * 4);
            uint value = U32(field);
            if (value == 0)
                return;
            if (value == 0xffffffff)
            {
                uint count = varWeaponDef + L.WeaponDef.accuracyGraphKnotCount + (uint)(index * 4);
                varvec2_t = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varvec2_t;
                W32(field, varvec2_t);
                Load_Stream(true, varvec2_t, I32(count) * 8);
            }
            else
            {
                W32(field, DB_ConvertOffsetToPointer(value));
            }
        }
        void FlameTable(int offset)
        {
            uint value = U32(varWeaponDef + (uint)offset);
            if (value == 0)
                return;
            if (value == 0xffffffff)
            {
                varflameTable = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varflameTable;
                W32(varWeaponDef + (uint)offset, varflameTable);
                Load_flameTable();
            }
            else
            {
                W32(varWeaponDef + (uint)offset, DB_ConvertOffsetToPointer(value));
            }
        }

        Str(L.WeaponDef.szOverlayName);
        ModelArray16(L.WeaponDef.gunXModel);
        Model(L.WeaponDef.handXModel);
        Str(L.WeaponDef.szModeName);
        ScriptStrings20(L.WeaponDef.notetrackSoundMapKeys);
        ScriptStrings20(L.WeaponDef.notetrackSoundMapValues);
        Str(L.WeaponDef.parentWeaponName);
        Fx(L.WeaponDef.viewFlashEffect);
        Fx(L.WeaponDef.worldFlashEffect);
        Fx(L.WeaponDef.barrelCooldownEffect);
        Str(L.WeaponDef.pickupSound);
        Str(L.WeaponDef.pickupSoundPlayer);
        Str(L.WeaponDef.ammoPickupSound);
        Str(L.WeaponDef.ammoPickupSoundPlayer);
        Str(L.WeaponDef.projectileSound);
        Str(L.WeaponDef.pullbackSound);
        Str(L.WeaponDef.pullbackSoundPlayer);
        Str(L.WeaponDef.fireSound);
        Str(L.WeaponDef.fireSoundPlayer);
        Str(L.WeaponDef.fireLoopSound);
        Str(L.WeaponDef.fireLoopSoundPlayer);
        Str(L.WeaponDef.fireLoopEndSound);
        Str(L.WeaponDef.fireLoopEndSoundPlayer);
        Str(L.WeaponDef.fireStartSound);
        Str(L.WeaponDef.fireStopSound);
        Str(L.WeaponDef.fireKillcamSound);
        Str(L.WeaponDef.fireStartSoundPlayer);
        Str(L.WeaponDef.fireStopSoundPlayer);
        Str(L.WeaponDef.fireKillcamSoundPlayer);
        Str(L.WeaponDef.fireLastSound);
        Str(L.WeaponDef.fireLastSoundPlayer);
        Str(L.WeaponDef.emptyFireSound);
        Str(L.WeaponDef.emptyFireSoundPlayer);
        Str(L.WeaponDef.crackSound);
        Str(L.WeaponDef.whizbySound);
        Str(L.WeaponDef.meleeSwipeSound);
        Str(L.WeaponDef.meleeSwipeSoundPlayer);
        Str(L.WeaponDef.meleeHitSound);
        Str(L.WeaponDef.meleeMissSound);
        Str(L.WeaponDef.rechamberSound);
        Str(L.WeaponDef.rechamberSoundPlayer);
        Str(L.WeaponDef.reloadSound);
        Str(L.WeaponDef.reloadSoundPlayer);
        Str(L.WeaponDef.reloadEmptySound);
        Str(L.WeaponDef.reloadEmptySoundPlayer);
        Str(L.WeaponDef.reloadStartSound);
        Str(L.WeaponDef.reloadStartSoundPlayer);
        Str(L.WeaponDef.reloadEndSound);
        Str(L.WeaponDef.reloadEndSoundPlayer);
        Str(L.WeaponDef.rotateLoopSound);
        Str(L.WeaponDef.rotateLoopSoundPlayer);
        Str(L.WeaponDef.rotateStopSound);
        Str(L.WeaponDef.rotateStopSoundPlayer);
        Str(L.WeaponDef.deploySound);
        Str(L.WeaponDef.deploySoundPlayer);
        Str(L.WeaponDef.finishDeploySound);
        Str(L.WeaponDef.finishDeploySoundPlayer);
        Str(L.WeaponDef.breakdownSound);
        Str(L.WeaponDef.breakdownSoundPlayer);
        Str(L.WeaponDef.finishBreakdownSound);
        Str(L.WeaponDef.finishBreakdownSoundPlayer);
        Str(L.WeaponDef.detonateSound);
        Str(L.WeaponDef.detonateSoundPlayer);
        Str(L.WeaponDef.nightVisionWearSound);
        Str(L.WeaponDef.nightVisionWearSoundPlayer);
        Str(L.WeaponDef.nightVisionRemoveSound);
        Str(L.WeaponDef.nightVisionRemoveSoundPlayer);
        Str(L.WeaponDef.altSwitchSound);
        Str(L.WeaponDef.altSwitchSoundPlayer);
        Str(L.WeaponDef.raiseSound);
        Str(L.WeaponDef.raiseSoundPlayer);
        Str(L.WeaponDef.firstRaiseSound);
        Str(L.WeaponDef.firstRaiseSoundPlayer);
        Str(L.WeaponDef.adsRaiseSoundPlayer);
        Str(L.WeaponDef.adsLowerSoundPlayer);
        Str(L.WeaponDef.putawaySound);
        Str(L.WeaponDef.putawaySoundPlayer);
        Str(L.WeaponDef.overheatSound);
        Str(L.WeaponDef.overheatSoundPlayer);
        Str(L.WeaponDef.adsZoomSound);
        Str(L.WeaponDef.shellCasing);
        Str(L.WeaponDef.shellCasingPlayer);
        uint bounce = U32(varWeaponDef + L.WeaponDef.bounceSound);
        if (bounce != 0)
        {
            if (bounce == 0xffffffff)
            {
                varXString = (g_streamPos + 3) & 0xfffffffc;
                W32(varWeaponDef + L.WeaponDef.bounceSound, varXString);
                g_streamPos = varXString;
                Load_XStringArray(true, 0x20);
            }
            else
            {
                W32(varWeaponDef + L.WeaponDef.bounceSound, DB_ConvertOffsetToPointer(bounce));
            }
        }
        Str(L.WeaponDef.standMountedWeapdef);
        Str(L.WeaponDef.crouchMountedWeapdef);
        Str(L.WeaponDef.proneMountedWeapdef);
        Fx(L.WeaponDef.viewShellEjectEffect);
        Fx(L.WeaponDef.worldShellEjectEffect);
        Fx(L.WeaponDef.viewLastShotEjectEffect);
        Fx(L.WeaponDef.worldLastShotEjectEffect);
        Mat(L.WeaponDef.reticleCenter);
        Mat(L.WeaponDef.reticleSide);
        ModelArray16(L.WeaponDef.worldModel);
        Model(L.WeaponDef.worldClipModel);
        Model(L.WeaponDef.rocketModel);
        Model(L.WeaponDef.mountedModel);
        Model(L.WeaponDef.additionalMeleeModel);
        Mat(L.WeaponDef.fireTypeIcon);
        Mat(L.WeaponDef.hudIcon);
        Mat(L.WeaponDef.ammoCounterIcon);
        Str(L.WeaponDef.szSharedAmmoCapName);
        // Inlined Load_ScriptString: the stored index becomes that script-string entry's SL handle.
        varScriptString = varWeaponDef + L.WeaponDef.explosionTag;
        varXString = varWeaponDef + L.WeaponDef.spinLoopSound;
        {
            uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
            W16(varScriptString, U16(strings + U16(varWeaponDef + L.WeaponDef.explosionTag) * 4u));
        }
        Load_XString();
        Str(L.WeaponDef.spinLoopSoundPlayer);
        Str(L.WeaponDef.startSpinSound);
        Str(L.WeaponDef.startSpinSoundPlayer);
        Str(L.WeaponDef.stopSpinSound);
        Str(L.WeaponDef.stopSpinSoundPlayer);
        Str(L.WeaponDef.stackSound);
        Mat(L.WeaponDef.killIcon);
        Mat(L.WeaponDef.indicatorIcon);
        Str(L.WeaponDef.szSpawnedGrenadeWeaponName);
        Str(L.WeaponDef.szDualWieldWeaponName);
        Model(L.WeaponDef.projectileModel);
        Fx(L.WeaponDef.projExplosionEffect);
        Fx(L.WeaponDef.projExplosionEffect2);
        Fx(L.WeaponDef.projExplosionEffect3);
        Fx(L.WeaponDef.projExplosionEffect4);
        Fx(L.WeaponDef.projExplosionEffect5);
        Fx(L.WeaponDef.projDudEffect);
        Str(L.WeaponDef.projExplosionSound);
        Str(L.WeaponDef.projDudSound);
        Str(L.WeaponDef.mortarShellSound);
        Str(L.WeaponDef.tankShellSound);
        Floats(L.WeaponDef.parallelBounce, 0x80);
        Floats(L.WeaponDef.perpendicularBounce, 0x80);
        Fx(L.WeaponDef.projTrailEffect);
        Fx(L.WeaponDef.projIgnitionEffect);
        Str(L.WeaponDef.projIgnitionSound);
        Str(L.WeaponDef.accuracyGraphName);
        Knots(L.WeaponDef.accuracyGraphKnots, 0);
        Knots(L.WeaponDef.originalAccuracyGraphKnots, 0);
        Str(L.WeaponDef.accuracyGraphName + 4);
        Knots(L.WeaponDef.accuracyGraphKnots, 1);
        Knots(L.WeaponDef.originalAccuracyGraphKnots, 1);
        Str(L.WeaponDef.szUseHintString);
        Str(L.WeaponDef.dropHintString);
        Str(L.WeaponDef.szScript);
        Floats(L.WeaponDef.locationDamageMultipliers, 0x54);
        Str(L.WeaponDef.fireRumble);
        Str(L.WeaponDef.meleeImpactRumble);
        Str(L.WeaponDef.reloadRumble);
        Str(L.WeaponDef.explosionRumble);
        varTracerDefPtr = varWeaponDef + L.WeaponDef.tracerType;
        Load_TracerDefPtr();
        varTracerDefPtr = varWeaponDef + L.WeaponDef.enemyTracerType;
        Load_TracerDefPtr();
        Str(L.WeaponDef.flameTableFirstPerson);
        Str(L.WeaponDef.flameTableThirdPerson);
        FlameTable(L.WeaponDef.flameTableFirstPersonPtr);
        FlameTable(L.WeaponDef.flameTableThirdPersonPtr);
        Fx(L.WeaponDef.tagFx_preparationEffect);
        Fx(L.WeaponDef.tagFlash_preparationEffect);
        Fx(L.WeaponDef.meleeSwipeEffect);
        Fx(L.WeaponDef.meleeImpactEffect);
        Fx(L.WeaponDef.meleeImpactNoBloodEffect);
        Str(L.WeaponDef.throwBackType);
        varWeaponCamoPtr = varWeaponDef + L.WeaponDef.weaponCamo;
        Load_WeaponCamoPtr();
    }

    // ===== 00521310: Load_WeaponVariantDef =====
    void Load_WeaponVariantDef()
    {
        if (!Load_Stream(true, varWeaponVariantDef, L.WeaponVariantDef.Size))
            return;
        DB_PushStreamPos(5);
        void Str(int offset)
        {
            varXString = varWeaponVariantDef + (uint)offset;
            Load_XString();
        }
        void Mat(int offset)
        {
            varMaterialHandle = varWeaponVariantDef + (uint)offset;
            Load_MaterialHandle(false);
        }
        // XModel*[8] inline array (attachViewModel / attachWorldModel).
        void ModelArray8(int offset)
        {
            uint value = U32(varWeaponVariantDef + (uint)offset);
            if (value == 0)
                return;
            if (value == 0xffffffff)
            {
                varXModelPtr = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varXModelPtr;
                W32(varWeaponVariantDef + (uint)offset, varXModelPtr);
                if (Load_Stream(true, varXModelPtr, 0x20))
                {
                    uint slot = varXModelPtr;
                    for (int i = 8; i != 0; --i, slot += 4)
                    {
                        varXModelPtr = slot;
                        Load_XModelPtr();
                    }
                }
            }
            else
            {
                W32(varWeaponVariantDef + (uint)offset, DB_ConvertOffsetToPointer(value));
            }
        }
        void Strings(int offset, int count)
        {
            uint value = U32(varWeaponVariantDef + (uint)offset);
            if (value == 0)
                return;
            if (value == 0xffffffff)
            {
                varXString = (g_streamPos + 3) & 0xfffffffc;
                W32(varWeaponVariantDef + (uint)offset, varXString);
                g_streamPos = varXString;
                Load_XStringArray(true, count);
            }
            else
            {
                W32(varWeaponVariantDef + (uint)offset, DB_ConvertOffsetToPointer(value));
            }
        }

        Str(L.WeaponVariantDef.szInternalName);
        uint weapDef = U32(varWeaponVariantDef + L.WeaponVariantDef.weapDef);
        if (weapDef != 0)
        {
            if (weapDef == 0xffffffff)
            {
                varWeaponDef = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varWeaponDef;
                W32(varWeaponVariantDef + L.WeaponVariantDef.weapDef, varWeaponDef);
                Load_WeaponDef();
            }
            else
            {
                W32(varWeaponVariantDef + L.WeaponVariantDef.weapDef, DB_ConvertOffsetToPointer(weapDef));
            }
        }
        Str(L.WeaponVariantDef.szDisplayName);
        Str(L.WeaponVariantDef.szAltWeaponName);
        Str(L.WeaponVariantDef.szAttachmentUnique);
        uint attachments = U32(varWeaponVariantDef + L.WeaponVariantDef.attachments);
        if (attachments != 0)
        {
            if (attachments == 0xffffffff)
            {
                varWeaponAttachmentPtr = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varWeaponAttachmentPtr;
                W32(varWeaponVariantDef + L.WeaponVariantDef.attachments, varWeaponAttachmentPtr);
                Load_WeaponAttachmentPtrArray();
            }
            else
            {
                W32(varWeaponVariantDef + L.WeaponVariantDef.attachments, DB_ConvertOffsetToPointer(attachments));
            }
        }
        uint uniques = U32(varWeaponVariantDef + L.WeaponVariantDef.attachmentUniques);
        if (uniques != 0)
        {
            if (uniques == 0xffffffff)
            {
                varWeaponAttachmentUniquePtr = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varWeaponAttachmentUniquePtr;
                W32(varWeaponVariantDef + L.WeaponVariantDef.attachmentUniques, varWeaponAttachmentUniquePtr);
                Load_WeaponAttachmentUniquePtrArray();
            }
            else
            {
                W32(varWeaponVariantDef + L.WeaponVariantDef.attachmentUniques, DB_ConvertOffsetToPointer(uniques));
            }
        }
        Strings(L.WeaponVariantDef.szXAnims, 0x58);
        uint hideTags = U32(varWeaponVariantDef + L.WeaponVariantDef.hideTags);
        if (hideTags != 0)
        {
            if (hideTags == 0xffffffff)
            {
                varScriptString = (g_streamPos + 1) & 0xfffffffe;
                W32(varWeaponVariantDef + L.WeaponVariantDef.hideTags, varScriptString);
                g_streamPos = varScriptString;
                Load_ScriptStringArray(true, 0x20);
            }
            else
            {
                W32(varWeaponVariantDef + L.WeaponVariantDef.hideTags, DB_ConvertOffsetToPointer(hideTags));
            }
        }
        ModelArray8(L.WeaponVariantDef.attachViewModel);
        ModelArray8(L.WeaponVariantDef.attachWorldModel);
        Strings(L.WeaponVariantDef.attachViewModelTag, 8);
        Strings(L.WeaponVariantDef.attachWorldModelTag, 8);
        Str(L.WeaponVariantDef.szAmmoDisplayName);
        Str(L.WeaponVariantDef.szAmmoName);
        Str(L.WeaponVariantDef.szClipName);
        Mat(L.WeaponVariantDef.overlayMaterial);
        Mat(L.WeaponVariantDef.overlayMaterialLowRes);
        Mat(L.WeaponVariantDef.dpadIcon);
        DB_PopStreamPos();
    }

    // ===== 005217c0: Load_WeaponVariantDefPtr =====
    void Load_WeaponVariantDefPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varWeaponVariantDefPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varWeaponVariantDefPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varWeaponVariantDef = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varWeaponVariantDef;
            W32(varWeaponVariantDefPtr, varWeaponVariantDef);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_WeaponVariantDef();
            uint slot = varWeaponVariantDefPtr;
            W32(slot, DB_AddXAsset(XAssetType.Weapon, U32(varWeaponVariantDefPtr)));
            if (inserted != 0)
                W32(inserted, U32(varWeaponVariantDefPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 0051c6b0: Load_windowDef_t =====
    void Load_windowDef_t()
    {
        varXString = varwindowDef_t + L.windowDef_t.name;
        Load_XString();
        varXString = varwindowDef_t + L.windowDef_t.group;
        Load_XString();
        varMaterialHandle = varwindowDef_t + L.windowDef_t.background;
        Load_MaterialHandle(false);
    }

    // ===== 00514460: Load_XAnimDeltaPart =====
    // Retail's case 1/2 zeroes trans/quat2/quat, i.e. the whole 0xc-byte struct, as Load_Stream does. Retail
    // aligns the first child with (streamPosBeforePart + 0xf) & ~3, i.e. (g_streamPos + 3) & ~3 after the advance.
    void Load_XAnimDeltaPart()
    {
        if (!Load_Stream(true, varXAnimDeltaPart, L.XAnimDeltaPart.Size))
            return;
        uint part = varXAnimDeltaPart;
        if (U32(part + L.XAnimDeltaPart.trans) != 0)
        {
            varXAnimPartTrans = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXAnimPartTrans;
            W32(part + L.XAnimDeltaPart.trans, varXAnimPartTrans);
            Load_XAnimPartTrans();
            part = varXAnimDeltaPart;
        }
        if (U32(part + L.XAnimDeltaPart.quat2) != 0)
        {
            varXAnimDeltaPartQuat2 = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXAnimDeltaPartQuat2;
            W32(part + L.XAnimDeltaPart.quat2, varXAnimDeltaPartQuat2);
            Load_XAnimDeltaPartQuat2();
            part = varXAnimDeltaPart;
        }
        if (U32(part + L.XAnimDeltaPart.quat) != 0)
        {
            varXAnimDeltaPartQuat = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXAnimDeltaPartQuat;
            W32(part + L.XAnimDeltaPart.quat, varXAnimDeltaPartQuat);
            Load_XAnimDeltaPartQuat();
        }
    }

    // ===== 005143a0: Load_XAnimDeltaPartQuat =====
    // Only the 4-byte header (size + pad) streams here; the union continues unconditionally, even for case 7.
    void Load_XAnimDeltaPartQuat()
    {
        Load_Stream(true, varXAnimDeltaPartQuat, 4);
        varXAnimDeltaPartQuatData = varXAnimDeltaPartQuat + L.XAnimDeltaPartQuat.u;
        if (U16(varXAnimDeltaPartQuat + L.XAnimDeltaPartQuat.size) == 0)
        {
            varXQuat = varXAnimDeltaPartQuatData;
            Load_XQuat();
            return;
        }
        varXAnimDeltaPartQuatDataFrames = varXAnimDeltaPartQuatData;
        Load_XAnimDeltaPartQuatDataFrames();
    }

    // ===== 005141b0: Load_XAnimDeltaPartQuat2 =====
    void Load_XAnimDeltaPartQuat2()
    {
        Load_Stream(true, varXAnimDeltaPartQuat2, 4);
        varXAnimDeltaPartQuatData2 = varXAnimDeltaPartQuat2 + L.XAnimDeltaPartQuat2.u;
        if (U16(varXAnimDeltaPartQuat2 + L.XAnimDeltaPartQuat2.size) == 0)
        {
            varXQuat2 = varXAnimDeltaPartQuatData2;
            Load_XQuat2();
            return;
        }
        varXAnimDeltaPartQuatDataFrames2 = varXAnimDeltaPartQuatData2;
        Load_XAnimDeltaPartQuatDataFrames2();
    }

    // ===== 00514270: Load_XAnimDeltaPartQuatDataFrames =====
    // Only `frames` (4 bytes) streams first; the indices follow unconditionally.
    void Load_XAnimDeltaPartQuatDataFrames()
    {
        Load_Stream(true, varXAnimDeltaPartQuatDataFrames, 4);
        varXAnimDynamicIndicesDeltaQuat = varXAnimDeltaPartQuatDataFrames + L.XAnimDeltaPartQuatDataFrames.indices;
        int size;
        if (U16(varXAnimParts + L.XAnimParts.numframes) < 0x100)
        {
            size = U16(varXAnimDeltaPartQuat + L.XAnimDeltaPartQuat.size) + 1;
            varbyte = varXAnimDynamicIndicesDeltaQuat;
        }
        else
        {
            size = U16(varXAnimDeltaPartQuat + L.XAnimDeltaPartQuat.size) * 2 + 2;
            varUnsignedShort = varXAnimDynamicIndicesDeltaQuat;
        }
        Load_Stream(true, varXAnimDynamicIndicesDeltaQuat, size);
        uint frames = varXAnimDeltaPartQuatDataFrames + L.XAnimDeltaPartQuatDataFrames.frames;
        if (U32(frames) != 0)
        {
            varXQuat = (g_streamPos + 3) & 0xfffffffc;
            W32(frames, varXQuat);
            g_streamPos = varXQuat;
            int count = U16(varXAnimDeltaPartQuat + L.XAnimDeltaPartQuat.size);
            if (count != 0)
            {
                Load_Stream(true, varXQuat, (count + 1) * 8);
                return;
            }
            Load_Stream(true, varXQuat, 0);
        }
    }

    // ===== 00514080: Load_XAnimDeltaPartQuatDataFrames2 =====
    void Load_XAnimDeltaPartQuatDataFrames2()
    {
        Load_Stream(true, varXAnimDeltaPartQuatDataFrames2, 4);
        varXAnimDynamicIndicesDeltaQuat2 = varXAnimDeltaPartQuatDataFrames2 + L.XAnimDeltaPartQuatDataFrames2.indices;
        int size;
        if (U16(varXAnimParts + L.XAnimParts.numframes) < 0x100)
        {
            size = U16(varXAnimDeltaPartQuat2 + L.XAnimDeltaPartQuat2.size) + 1;
            varbyte = varXAnimDynamicIndicesDeltaQuat2;
        }
        else
        {
            size = U16(varXAnimDeltaPartQuat2 + L.XAnimDeltaPartQuat2.size) * 2 + 2;
            varUnsignedShort = varXAnimDynamicIndicesDeltaQuat2;
        }
        Load_Stream(true, varXAnimDynamicIndicesDeltaQuat2, size);
        uint frames = varXAnimDeltaPartQuatDataFrames2 + L.XAnimDeltaPartQuatDataFrames2.frames;
        if (U32(frames) != 0)
        {
            varXQuat2 = (g_streamPos + 3) & 0xfffffffc;
            W32(frames, varXQuat2);
            g_streamPos = varXQuat2;
            int count = U16(varXAnimDeltaPartQuat2 + L.XAnimDeltaPartQuat2.size);
            if (count != 0)
            {
                Load_Stream(true, varXQuat2, (count + 1) * 4);
                return;
            }
            Load_Stream(true, varXQuat2, 0);
        }
    }

    // ===== 00514570: Load_XAnimDynamicFrames =====
    void Load_XAnimDynamicFrames()
    {
        uint trans = varXAnimPartTrans;
        if (U8(trans + L.XAnimPartTrans.smallTrans) == 0)
        {
            if (U32(varXAnimDynamicFrames + L.XAnimDynamicFrames._1) != 0)
            {
                varUShortVec = (g_streamPos + 3) & 0xfffffffc;
                W32(varXAnimDynamicFrames + L.XAnimDynamicFrames._2, varUShortVec);
                int size = U16(trans + L.XAnimPartTrans.size);
                g_streamPos = varUShortVec;
                if (size != 0)
                {
                    Load_Stream(true, varUShortVec, (size + 1) * 6);
                    return;
                }
                Load_Stream(true, varUShortVec, 0);
            }
        }
        else if (U32(varXAnimDynamicFrames + L.XAnimDynamicFrames._1) != 0)
        {
            W32(varXAnimDynamicFrames + L.XAnimDynamicFrames._1, g_streamPos);
            int size = U16(trans + L.XAnimPartTrans.size);
            varByteVec = g_streamPos;
            if (size != 0)
            {
                Load_Stream(true, g_streamPos, (size + 1) * 3);
                return;
            }
            Load_Stream(true, g_streamPos, 0);
        }
    }

    // ===== 00514010: Load_XAnimIndices =====
    void Load_XAnimIndices()
    {
        uint parts = varXAnimParts;
        if (U16(parts + L.XAnimParts.numframes) < 0x100)
        {
            if (U32(varXAnimIndices + L.XAnimIndices._1) != 0)
            {
                W32(varXAnimIndices + L.XAnimIndices._1, g_streamPos);
                varbyte = g_streamPos;
                Load_Stream(true, g_streamPos, I32(parts + L.XAnimParts.indexCount));
            }
        }
        else if (U32(varXAnimIndices + L.XAnimIndices._1) != 0)
        {
            varushort = (g_streamPos + 1) & 0xfffffffe;
            W32(varXAnimIndices + L.XAnimIndices._1, varushort);
            g_streamPos = varushort;
            Load_Stream(true, varushort, I32(parts + L.XAnimParts.indexCount) * 2);
        }
    }

    // ===== 005147d0: Load_XAnimNotifyInfoArray =====
    void Load_XAnimNotifyInfoArray(int count)
    {
        if (!Load_Stream(true, varXAnimNotifyInfo, count * L.XAnimNotifyInfo.Size))
            return;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        uint info = varXAnimNotifyInfo;
        for (; count > 0; --count, info += L.XAnimNotifyInfo.Size)
        {
            varXAnimNotifyInfo = info;
            varScriptString = info + L.XAnimNotifyInfo.name;
            W16(info + L.XAnimNotifyInfo.name, U16(strings + U16(info + L.XAnimNotifyInfo.name) * 4u));
        }
    }

    // ===== 00514830: Load_XAnimParts =====
    void Load_XAnimParts()
    {
        if (!Load_Stream(true, varXAnimParts, L.XAnimParts.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varXAnimParts + L.XAnimParts.name;
        Load_XString();
        uint parts = varXAnimParts;
        if (U32(parts + L.XAnimParts.names) != 0)
        {
            varScriptString = (g_streamPos + 1) & 0xfffffffe;
            W32(parts + L.XAnimParts.names, varScriptString);
            g_streamPos = varScriptString;
            Load_ScriptStringArray(true, U8(parts + L.XAnimParts.boneCount + 9));
        }
        parts = varXAnimParts;
        if (U32(parts + L.XAnimParts.notify) != 0)
        {
            varXAnimNotifyInfo = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXAnimNotifyInfo;
            W32(parts + L.XAnimParts.notify, varXAnimNotifyInfo);
            Load_XAnimNotifyInfoArray(U8(parts + L.XAnimParts.notifyCount));
        }
        if (U32(varXAnimParts + L.XAnimParts.deltaPart) != 0)
        {
            varXAnimDeltaPart = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXAnimDeltaPart;
            W32(varXAnimParts + L.XAnimParts.deltaPart, varXAnimDeltaPart);
            Load_XAnimDeltaPart();
        }
        uint pos = g_streamPos;
        if (U32(varXAnimParts + L.XAnimParts.dataByte) != 0)
        {
            uint count = varXAnimParts + L.XAnimParts.dataByteCount;
            W32(varXAnimParts + L.XAnimParts.dataByte, g_streamPos);
            varbyte = pos;
            Load_Stream(true, pos, U16(count));
        }
        if (U32(varXAnimParts + L.XAnimParts.dataShort) != 0)
        {
            uint count = varXAnimParts + L.XAnimParts.dataShortCount;
            varshort = (g_streamPos + 1) & 0xfffffffe;
            g_streamPos = varshort;
            W32(varXAnimParts + L.XAnimParts.dataShort, varshort);
            Load_Stream(true, varshort, U16(count) * 2);
        }
        if (U32(varXAnimParts + L.XAnimParts.dataInt) != 0)
        {
            uint count = varXAnimParts + L.XAnimParts.dataIntCount;
            varint = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varint;
            W32(varXAnimParts + L.XAnimParts.dataInt, varint);
            Load_Stream(true, varint, U16(count) * 4);
        }
        if (U32(varXAnimParts + L.XAnimParts.randomDataShort) != 0)
        {
            uint count = varXAnimParts + L.XAnimParts.randomDataShortCount;
            varshort = (g_streamPos + 1) & 0xfffffffe;
            g_streamPos = varshort;
            W32(varXAnimParts + L.XAnimParts.randomDataShort, varshort);
            Load_Stream(true, varshort, unchecked((int)(U32(count) * 2)));
        }
        pos = g_streamPos;
        if (U32(varXAnimParts + L.XAnimParts.randomDataByte) != 0)
        {
            uint count = varXAnimParts + L.XAnimParts.randomDataByteCount;
            W32(varXAnimParts + L.XAnimParts.randomDataByte, g_streamPos);
            varbyte = pos;
            Load_Stream(true, pos, U16(count));
        }
        if (U32(varXAnimParts + L.XAnimParts.randomDataInt) != 0)
        {
            uint count = varXAnimParts + L.XAnimParts.randomDataIntCount;
            varint = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varint;
            W32(varXAnimParts + L.XAnimParts.randomDataInt, varint);
            Load_Stream(true, varint, U16(count) * 4);
        }
        varXAnimIndices = varXAnimParts + L.XAnimParts.indices;
        Load_XAnimIndices();
        DB_PopStreamPos();
    }

    // ===== 00514ac0: Load_XAnimPartsPtr =====
    void Load_XAnimPartsPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varXAnimPartsPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varXAnimPartsPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varXAnimParts = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXAnimParts;
            W32(varXAnimPartsPtr, varXAnimParts);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_XAnimParts();
            uint slot = varXAnimPartsPtr;
            W32(slot, DB_AddXAsset(XAssetType.XAnimParts, U32(varXAnimPartsPtr)));
            if (inserted != 0)
                W32(inserted, U32(varXAnimPartsPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00514710: Load_XAnimPartTrans =====
    // Only the 4-byte header (size, smallTrans, pad) streams; the union continues unconditionally.
    void Load_XAnimPartTrans()
    {
        Load_Stream(true, varXAnimPartTrans, 4);
        varXAnimPartTransData = varXAnimPartTrans + L.XAnimPartTrans.u;
        if (U16(varXAnimPartTrans + L.XAnimPartTrans.size) == 0)
        {
            varvec3_t = varXAnimPartTransData;
            Load_vec3_t();
            return;
        }
        varXAnimPartTransFrames = varXAnimPartTransData;
        Load_XAnimPartTransFrames();
    }

    // ===== 00514610: Load_XAnimPartTransFrames =====
    // mins/size/frames (0x1c bytes) stream first; retail's case 1/2 zeroes exactly those 0x1c bytes.
    void Load_XAnimPartTransFrames()
    {
        Load_Stream(true, varXAnimPartTransFrames, 0x1c);
        uint frames = varXAnimPartTransFrames;
        varXAnimDynamicIndicesTrans = frames + L.XAnimPartTransFrames.indices;
        int size;
        if (U16(varXAnimParts + L.XAnimParts.numframes) < 0x100)
        {
            size = U16(varXAnimPartTrans + L.XAnimPartTrans.size) + 1;
            varbyte = varXAnimDynamicIndicesTrans;
        }
        else
        {
            size = U16(varXAnimPartTrans + L.XAnimPartTrans.size) * 2 + 2;
            varUnsignedShort = varXAnimDynamicIndicesTrans;
        }
        Load_Stream(true, varXAnimDynamicIndicesTrans, size);
        varXAnimDynamicFrames = varXAnimPartTransFrames + L.XAnimPartTransFrames.frames;
        Load_XAnimDynamicFrames();
    }

    // ===== 00527c20: Load_XAssetHeader =====
    void Load_XAssetHeader()
    {
        XAssetType type = (XAssetType)U32(varXAsset + L.XAsset.type);
        uint header = varXAssetHeader;
        switch (type)
        {
            case XAssetType.PhysPreset:
                varPhysPresetPtr = header + L.XAssetHeader.physPreset;
                Load_PhysPresetPtr();
                return;
            case XAssetType.PhysConstraints:
                varPhysConstraintsPtr = header + L.XAssetHeader.physConstraints;
                Load_PhysConstraintsPtr();
                return;
            case XAssetType.DestructibleDef:
                varDestructibleDefPtr = header + L.XAssetHeader.destructibleDef;
                Load_DestructibleDefPtr();
                return;
            case XAssetType.XAnimParts:
                varXAnimPartsPtr = header + L.XAssetHeader.parts;
                Load_XAnimPartsPtr();
                return;
            case XAssetType.XModel:
                varXModelPtr = header + L.XAssetHeader.model;
                Load_XModelPtr();
                return;
            case XAssetType.Material:
                varMaterialHandle = header + L.XAssetHeader.material;
                Load_MaterialHandle(false);
                return;
            case XAssetType.TechniqueSet:
                varMaterialTechniqueSetPtr = header + L.XAssetHeader.techniqueSet;
                Load_MaterialTechniqueSetPtr();
                return;
            case XAssetType.Image:
                varGfxImagePtr = header + L.XAssetHeader.image;
                Load_GfxImagePtr();
                return;
            case XAssetType.Sound:
                varSndBankPtr = header + L.XAssetHeader.sound;
                Load_SndBankPtr();
                return;
            case XAssetType.SoundPatch:
                varSndPatchPtr = header + L.XAssetHeader.soundPatch;
                Load_SndPatchPtr();
                return;
            case XAssetType.ClipMap:
            case XAssetType.ClipMapPvs:
                varclipMap_ptr = header + L.XAssetHeader.clipMap;
                Load_clipMap_ptr();
                return;
            case XAssetType.ComWorld:
                varComWorldPtr = header + L.XAssetHeader.comWorld;
                Load_ComWorldPtr();
                return;
            case XAssetType.GameWorldSp:
                varGameWorldSpPtr = header + L.XAssetHeader.gameWorldSp;
                Load_GameWorldSpPtr();
                return;
            case XAssetType.GameWorldMp:
                varGameWorldMpPtr = header + L.XAssetHeader.gameWorldMp;
                Load_GameWorldMpPtr();
                return;
            case XAssetType.MapEnts:
                varMapEntsPtr = header + L.XAssetHeader.mapEnts;
                Load_MapEntsPtr();
                return;
            case XAssetType.GfxWorld:
                varGfxWorldPtr = header + L.XAssetHeader.gfxWorld;
                Load_GfxWorldPtr();
                return;
            case XAssetType.LightDef:
                varGfxLightDefPtr = header + L.XAssetHeader.lightDef;
                Load_GfxLightDefPtr();
                return;
            case XAssetType.Font:
                varFontHandle = header + L.XAssetHeader.font;
                Load_FontHandle();
                return;
            case XAssetType.FontIcon:
                varFontIconHandle = header + L.XAssetHeader.fontIcon;
                Load_FontIconHandle();
                return;
            case XAssetType.MenuList:
                varMenuListPtr = header + L.XAssetHeader.menuList;
                Load_MenuListPtr();
                return;
            case XAssetType.Menu:
                varmenuDef_ptr = header + L.XAssetHeader.menu;
                Load_menuDef_ptr();
                return;
            case XAssetType.LocalizeEntry:
                varLocalizeEntryPtr = header + L.XAssetHeader.localize;
                Load_LocalizeEntryPtr();
                return;
            case XAssetType.Weapon:
                varWeaponVariantDefPtr = header + L.XAssetHeader.weapon;
                Load_WeaponVariantDefPtr();
                return;
            case XAssetType.Attachment:
                varWeaponAttachmentPtr = header + L.XAssetHeader.attachment;
                Load_WeaponAttachmentPtr();
                return;
            case XAssetType.AttachmentUnique:
                varWeaponAttachmentUniquePtr = header + L.XAssetHeader.attachmentUnique;
                Load_WeaponAttachmentUniquePtr();
                return;
            case XAssetType.WeaponCamo:
                varWeaponCamoPtr = header + L.XAssetHeader.weaponCamo;
                Load_WeaponCamoPtr();
                return;
            case XAssetType.SndDriverGlobals:
                varSndDriverGlobalsPtr = header + L.XAssetHeader.sndDriverGlobals;
                Load_SndDriverGlobalsPtr();
                return;
            case XAssetType.Fx:
                varFxEffectDefHandle = header + L.XAssetHeader.fx;
                Load_FxEffectDefHandle();
                return;
            case XAssetType.ImpactFx:
                varFxImpactTablePtr = header + L.XAssetHeader.impactFx;
                Load_FxImpactTablePtr();
                return;
            case XAssetType.RawFile:
                varRawFilePtr = header + L.XAssetHeader.rawfile;
                Load_RawFilePtr();
                return;
            case XAssetType.StringTable:
                varStringTablePtr = header + L.XAssetHeader.stringTable;
                Load_StringTablePtr();
                return;
            case XAssetType.Leaderboard:
                varLeaderboardDefPtr = header + L.XAssetHeader.leaderboardDef;
                Load_LeaderboardDefPtr();
                return;
            case XAssetType.XGlobals:
                varXGlobalsPtr = header + L.XAssetHeader.xGlobals;
                Load_XGlobalsPtr();
                return;
            case XAssetType.Ddl:
                varddlRoot_ptr = header + L.XAssetHeader.ddlRoot;
                Load_ddlRoot_ptr();
                return;
            case XAssetType.Glasses:
                varGlassesPtr = header + L.XAssetHeader.glasses;
                Load_GlassesPtr();
                return;
            case XAssetType.EmblemSet:
                varEmblemSetPtr = header + L.XAssetHeader.emblemSet;
                Load_EmblemSetPtr();
                return;
            case XAssetType.ScriptParseTree:
                varScriptParseTreePtr = header + L.XAssetHeader.scriptParseTree;
                Load_ScriptParseTreePtr();
                return;
            case XAssetType.KeyValuePairs:
                varKeyValuePairsPtr = header + L.XAssetHeader.keyValuePairs;
                Load_KeyValuePairsPtr();
                return;
            case XAssetType.VehicleDef:
                varVehicleDefPtr = header + L.XAssetHeader.vehicleDef;
                Load_VehicleDefPtr();
                return;
            case XAssetType.MemoryBlock:
                varMemoryBlockPtr = header + L.XAssetHeader.memoryBlock;
                Load_MemoryBlockPtr();
                return;
            case XAssetType.AddonMapEnts:
                varAddonMapEntsPtr = header + L.XAssetHeader.addonMapEnts;
                Load_AddonMapEntsPtr();
                return;
            case XAssetType.Tracer:
                varTracerDefPtr = header + L.XAssetHeader.tracerDef;
                Load_TracerDefPtr();
                return;
            case XAssetType.SkinnedVerts:
                varSkinnedVertsDefPtr = header + L.XAssetHeader.skinnedVertsDef;
                Load_SkinnedVertsDefPtr();
                return;
            case XAssetType.Qdb:
                varQdbPtr = header + L.XAssetHeader.qdb;
                Load_QdbPtr();
                return;
            case XAssetType.Slug:
                varSlugPtr = header + L.XAssetHeader.slug;
                Load_SlugPtr();
                return;
            case XAssetType.FootstepTable:
                varFootstepTableDefPtr = header + L.XAssetHeader.footstepTableDef;
                Load_FootstepTableDefPtr();
                return;
            case XAssetType.FootstepFxTable:
                varFootstepFXTableDefPtr = header + L.XAssetHeader.footstepFXTableDef;
                Load_FootstepFXTableDefPtr();
                return;
            case XAssetType.ZBarrier:
                varZBarrierDefPtr = header + L.XAssetHeader.zbarrierDef;
                Load_ZBarrierDefPtr();
                return;
        }
    }

    // ===== 00523a30: Load_XGlobals =====
    void Load_XGlobals()
    {
        if (!Load_Stream(true, varXGlobals, L.XGlobals.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varXGlobals + L.XGlobals.name;
        Load_XString();
        vargump_info_t = varXGlobals + L.XGlobals.gumps;
        Load_gump_info_tArray(I32(varXGlobals + L.XGlobals.gumpsCount));
        varoverlay_info_t = varXGlobals + L.XGlobals.overlays;
        Load_overlay_info_tArray(I32(varXGlobals + L.XGlobals.overlayCount));
        DB_PopStreamPos();
    }

    // ===== 00523b30: Load_XGlobalsPtr =====
    void Load_XGlobalsPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varXGlobalsPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varXGlobalsPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varXGlobals = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXGlobals;
            W32(varXGlobalsPtr, varXGlobals);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_XGlobals();
            uint slot = varXGlobalsPtr;
            W32(slot, DB_AddXAsset(XAssetType.XGlobals, U32(varXGlobalsPtr)));
            if (inserted != 0)
                W32(inserted, U32(varXGlobalsPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00517ba0: Load_XModel =====
    void Load_XModel()
    {
        if (!Load_Stream(true, varXModel, L.XModel.Size))
            return;
        DB_PushStreamPos(5);
        varXString = varXModel + L.XModel.name;
        Load_XString();
        uint model = varXModel;
        uint boneNamesField = varXModel + L.XModel.field5_0x8 + L.XModel_u_8.localBoneNames;
        uint boneNames = U32(boneNamesField);
        if (boneNames != 0)
        {
            if (boneNames == 0xffffffff)
            {
                varScriptString = (g_streamPos + 1) & 0xfffffffe;
                W32(boneNamesField, varScriptString);
                g_streamPos = varScriptString;
                Load_ScriptStringArray(true, U8(model + L.XModel.numBones));
                model = varXModel;
            }
            else
            {
                W32(boneNamesField, DB_ConvertOffsetToPointer(boneNames));
            }
        }
        uint pos = g_streamPos;
        uint parentListField = model + L.XModel.field6_0xc + L.XModel_u_12.localParentList;
        uint parentList = U32(parentListField);
        if (parentList != 0)
        {
            if (parentList == 0xffffffff)
            {
                W32(parentListField, g_streamPos);
                varbyte = pos;
                Load_Stream(true, pos, U8(model + L.XModel.numBones) - U8(model + L.XModel.numRootBones));
                model = varXModel;
            }
            else
            {
                W32(parentListField, DB_ConvertOffsetToPointer(parentList));
            }
        }
        uint quatsField = model + L.XModel.field7_0x10 + L.XModel_u_16.localQuats;
        uint quats = U32(quatsField);
        if (quats != 0)
        {
            if (quats == 0xffffffff)
            {
                varshort = (g_streamPos + 1) & 0xfffffffe;
                g_streamPos = varshort;
                W32(quatsField, varshort);
                Load_Stream(true, varshort, (U8(model + L.XModel.numBones) - U8(model + L.XModel.numRootBones)) * 8);
                model = varXModel;
            }
            else
            {
                W32(quatsField, DB_ConvertOffsetToPointer(quats));
            }
        }
        uint transField = model + L.XModel.field8_0x14 + L.XModel_u_20.localTrans;
        uint trans = U32(transField);
        if (trans != 0)
        {
            if (trans == 0xffffffff)
            {
                varfloat = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varfloat;
                W32(transField, varfloat);
                Load_Stream(true, varfloat, (U8(model + L.XModel.numBones) - U8(model + L.XModel.numRootBones)) * 0x10);
                model = varXModel;
            }
            else
            {
                W32(transField, DB_ConvertOffsetToPointer(trans));
            }
        }
        pos = g_streamPos;
        uint classification = U32(model + L.XModel.partClassification);
        if (classification != 0)
        {
            if (classification == 0xffffffff)
            {
                W32(model + L.XModel.partClassification, g_streamPos);
                varbyte = pos;
                Load_Stream(true, pos, U8(model + L.XModel.numBones));
                model = varXModel;
            }
            else
            {
                W32(model + L.XModel.partClassification, DB_ConvertOffsetToPointer(classification));
            }
        }
        uint baseMat = U32(model + L.XModel.baseMat);
        if (baseMat != 0)
        {
            if (baseMat == 0xffffffff)
            {
                varDObjAnimMat = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varDObjAnimMat;
                W32(model + L.XModel.baseMat, varDObjAnimMat);
                Load_Stream(true, varDObjAnimMat, U8(model + L.XModel.numBones) << 5);
                model = varXModel;
            }
            else
            {
                W32(model + L.XModel.baseMat, DB_ConvertOffsetToPointer(baseMat));
            }
        }
        if (U32(model + L.XModel.surfs) != 0)
        {
            varXSurface = (g_streamPos + 0xf) & 0xfffffff0;
            g_streamPos = varXSurface;
            W32(model + L.XModel.surfs, varXSurface);
            Load_XSurfaceArray(U8(model + L.XModel.numsurfs));
            model = varXModel;
        }
        if (U32(model + L.XModel.materialHandles) != 0)
        {
            varMaterialHandle = (g_streamPos + 3) & 0xfffffffc;
            W32(model + L.XModel.materialHandles, varMaterialHandle);
            g_streamPos = varMaterialHandle;
            Load_MaterialHandleArray(true, U8(model + L.XModel.numsurfs));
            model = varXModel;
        }
        if (U32(model + L.XModel.collSurfs) != 0)
        {
            varXModelCollSurf = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXModelCollSurf;
            W32(model + L.XModel.collSurfs, varXModelCollSurf);
            Load_XModelCollSurfArray(I32(model + L.XModel.numCollSurfs));
            model = varXModel;
        }
        uint boneInfoField = model + L.XModel.field17_0xa4 + L.XModel_u_164.localBoneInfo;
        if (U32(boneInfoField) != 0)
        {
            varXBoneInfo = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXBoneInfo;
            W32(boneInfoField, varXBoneInfo);
            Load_Stream(true, varXBoneInfo, U8(model + L.XModel.numBones) * 0x2c);
            model = varXModel;
        }
        if (U32(model + L.XModel.himipInvSqRadii) != 0)
        {
            varvec_t = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varvec_t;
            W32(model + L.XModel.himipInvSqRadii, varvec_t);
            Load_Stream(true, varvec_t, U8(model + L.XModel.numsurfs) * 4);
            model = varXModel;
        }
        varPhysPresetPtr = model + L.XModel.physPreset;
        Load_PhysPresetPtr();
        model = varXModel;
        if (U32(varXModel + L.XModel.collmaps) != 0)
        {
            varCollmap = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varCollmap;
            W32(varXModel + L.XModel.collmaps, varCollmap);
            Load_CollmapArray(U8(model + L.XModel.numCollmaps));
        }
        varPhysConstraintsPtr = varXModel + L.XModel.physConstraints;
        Load_PhysConstraintsPtr();
        DB_PopStreamPos();
    }

    // ===== 00517800: Load_XModelCollSurfArray =====
    void Load_XModelCollSurfArray(int count)
    {
        if (!Load_Stream(true, varXModelCollSurf, count * L.XModelCollSurf_s.Size))
            return;
        uint surf = varXModelCollSurf;
        for (; count > 0; --count, surf += L.XModelCollSurf_s.Size)
        {
            varXModelCollSurf = surf;
            if (U32(surf + L.XModelCollSurf_s.collTris) != 0)
            {
                varXModelCollTri = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varXModelCollTri;
                W32(surf + L.XModelCollSurf_s.collTris, varXModelCollTri);
                Load_Stream(true, varXModelCollTri, I32(surf + L.XModelCollSurf_s.numCollTris) * 0x30);
            }
        }
    }

    // ===== 00518080: Load_XModelPieceArray =====
    void Load_XModelPieceArray(int count)
    {
        if (!Load_Stream(true, varXModelPiece, count << 4))
            return;
        uint piece = varXModelPiece;
        for (; count > 0; --count, piece += L.XModelPiece.Size)
        {
            varXModelPtr = piece + L.XModelPiece.model;
            varXModelPiece = piece;
            Load_XModelPtr();
        }
    }

    // ===== 005180d0: Load_XModelPieces =====
    // Retail's case 1/2 zeroes name/numpieces/pieces, i.e. the whole 0xc-byte struct, as Load_Stream does.
    void Load_XModelPieces()
    {
        if (!Load_Stream(true, varXModelPieces, L.XModelPieces.Size))
            return;
        varXString = varXModelPieces + L.XModelPieces.name;
        Load_XString();
        uint pieces = varXModelPieces;
        if (U32(varXModelPieces + L.XModelPieces.pieces) != 0)
        {
            varXModelPiece = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXModelPiece;
            W32(varXModelPieces + L.XModelPieces.pieces, varXModelPiece);
            Load_XModelPieceArray(I32(pieces + L.XModelPieces.numpieces));
        }
    }

    // ===== 00517fd0: Load_XModelPtr =====
    void Load_XModelPtr()
    {
        DB_PushStreamPos(0);
        uint value = U32(varXModelPtr);
        if (value != 0)
        {
            if (value != 0xffffffff && value != 0xfffffffe)
            {
                W32(varXModelPtr, U32(DB_ConvertOffsetToPointer(value)));
                DB_PopStreamPos();
                return;
            }
            varXModel = (g_streamPos + 3) & 0xfffffffc;
            g_streamPos = varXModel;
            W32(varXModelPtr, varXModel);
            uint inserted = value == 0xfffffffe ? DB_InsertPointer() : 0;
            Load_XModel();
            uint slot = varXModelPtr;
            W32(slot, DB_AddXAsset(XAssetType.XModel, U32(varXModelPtr)));
            if (inserted != 0)
                W32(inserted, U32(varXModelPtr));
        }
        DB_PopStreamPos();
    }

    // ===== 00513ca0: Load_XQuat =====
    void Load_XQuat()
    {
        Load_Stream(true, varXQuat, 8);
    }

    // ===== 00513d50: Load_XQuat2 =====
    void Load_XQuat2()
    {
        Load_Stream(true, varXQuat2, 4);
    }

    // ===== 00515840: Load_XRigidVertListArray =====
    void Load_XRigidVertListArray(int count)
    {
        if (!Load_Stream(true, varXRigidVertList, count * L.XRigidVertList.Size))
            return;
        uint list = varXRigidVertList;
        for (; count > 0; --count, list += L.XRigidVertList.Size)
        {
            uint tree = U32(list + L.XRigidVertList.collisionTree);
            varXRigidVertList = list;
            if (tree == 0)
                continue;
            if (tree == 0xffffffff)
            {
                varXSurfaceCollisionTree = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varXSurfaceCollisionTree;
                W32(list + L.XRigidVertList.collisionTree, varXSurfaceCollisionTree);
                Load_XSurfaceCollisionTree();
            }
            else
            {
                W32(list + L.XRigidVertList.collisionTree, DB_ConvertOffsetToPointer(tree));
            }
        }
    }

    // ===== 00515a10: Load_XSurface =====
    // Renderer-disabled path: vb0 is stored as null (R_AllocStaticVertexBuffer omitted); indexBuffer is left as
    // streamed (R_AllocStaticIndexBuffer omitted, retail writes nothing there when the renderer is off).
    void Load_XSurface()
    {
        varXSurfaceVertexInfo = varXSurface + L.XSurface.vertInfo;
        Load_XSurfaceVertexInfo();
        varGfxPackedVertex0Union = varXSurface + L.XSurface.verts0;
        if ((U8(varXSurface + L.XSurface.flags) & 1) == 0)
            Load_GfxPackedVertex0Union();
        varGfxVertexBuffer = varXSurface + L.XSurface.vb0;
        W32(varXSurface + L.XSurface.vb0, 0);
        uint surface = varXSurface;
        uint vertListField = surface + L.XSurface.field12_0x28 + L.XSurface_u_40.vertList;
        uint vertList = U32(vertListField);
        if (vertList != 0)
        {
            if (vertList == 0xffffffff)
            {
                varXRigidVertList = (g_streamPos + 3) & 0xfffffffc;
                g_streamPos = varXRigidVertList;
                W32(vertListField, varXRigidVertList);
                Load_XRigidVertListArray(U8(surface + L.XSurface.vertListCount));
                surface = varXSurface;
            }
            else
            {
                W32(vertListField, DB_ConvertOffsetToPointer(vertList));
            }
        }
        uint triIndices = U32(surface + L.XSurface.triIndices);
        if (triIndices != 0)
        {
            if (triIndices == 0xffffffff)
            {
                varr_index16_t = (g_streamPos + 0xf) & 0xfffffff0;
                W32(surface + L.XSurface.triIndices, varr_index16_t);
                g_streamPos = varr_index16_t;
                Load_Stream(true, varr_index16_t, U16(surface + L.XSurface.triCount) * 6);
                surface = varXSurface;
            }
            else
            {
                W32(surface + L.XSurface.triIndices, DB_ConvertOffsetToPointer(triIndices));
            }
        }
        varGfxIndexBuffer = surface + L.XSurface.indexBuffer;
    }

    // ===== 00515bb0: Load_XSurfaceArray =====
    void Load_XSurfaceArray(int count)
    {
        if (!Load_Stream(true, varXSurface, count * L.XSurface.Size))
            return;
        uint surface = varXSurface;
        for (; count > 0; --count, surface += L.XSurface.Size)
        {
            varXSurface = surface;
            Load_XSurface();
        }
    }
}
