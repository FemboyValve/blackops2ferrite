namespace T6.Content;

/// <summary>
/// Diagnostic counts of one <see cref="T6WorldExtractor"/> run: what was taken from each retail source and what
/// was skipped and why. Filled by the extraction layers; consumed by the test tool and provider diagnostics.
/// </summary>
public sealed class T6WorldStats
{
    public string SourceEntityText { get; internal set; } = "";
    public IReadOnlyDictionary<string, int> SourceEntityClassnames { get; internal set; } = new Dictionary<string, int>();
    public string SourceAddonEntityText { get; internal set; } = "";
    public string? SourceAddonName { get; internal set; }
    public string? SourceAddonDefiningZone { get; internal set; }
    public int SourceBaseEntitiesParsed { get; internal set; }
    public int SourceAddonEntitiesParsed { get; internal set; }
    public string ComposedSourceEntityText { get; internal set; } = "";
    public IReadOnlyDictionary<string, int> ComposedSourceEntityClassnames { get; internal set; } = new Dictionary<string, int>();
    // Render: world surfaces (GfxWorld.dpvs.surfaces[0 .. models[0].surfaceCount)).
    public int WorldSurfaceCount { get; internal set; }
    public int WorldSurfacesEmitted { get; internal set; }
    public int WorldSurfacesOutsideDrawRanges { get; internal set; }
    public int WorldSurfacesSkippedNoDraw { get; internal set; }
    public int WorldSurfacesSkippedSky { get; internal set; }
    public int WorldSurfacesEmptyTris { get; internal set; }
    public int WorldVertexBases { get; internal set; }
    public int WorldVertices { get; internal set; }
    public int Lightmaps { get; internal set; }
    public int LightmappedSurfaces { get; internal set; }
    public int LightmapAtlasWidth { get; internal set; }
    public int LightmapAtlasHeight { get; internal set; }

    // Render: static models (GfxWorld.dpvs.smodelDrawInsts[0 .. smodelCount)).
    public int StaticModelInstances { get; internal set; }
    // Placements published as static-mesh instances.
    public int StaticModelsInstanced { get; internal set; }
    // Placements baked into the world geometry (the instance form cannot express them), by reason.
    public int StaticModelsBaked { get; internal set; }
    public int StaticModelsBakedMirrored { get; internal set; }
    public int StaticModelsBakedNonRigid { get; internal set; }
    public int StaticModelsBakedScale { get; internal set; }
    public int StaticVerticesBaked { get; internal set; }
    // Placements of an XModel whose LOD 0 draws nothing.
    public int StaticModelsWithoutGeometry { get; internal set; }
    // Instanced placements by the cull distance they publish (T6WorldGeometry.RetailCullDistance): the baked
    // GfxStaticModelDrawInst.cullDist, the placed XModel's LOD cull-out (XModelGetLodForDist) when that is nearer, or
    // none (retail never draws a placement whose cullDist or LOD distances are not positive).
    public int StaticModelsCullFromDrawInst { get; internal set; }
    public int StaticModelsCullFromModelLods { get; internal set; }
    // ... of which the placed XModel is a default entry (a copy of void).
    public int StaticModelsCullFromDefaultModelLods { get; internal set; }
    // The placements the model LOD cull-out tightened: origin, baked cullDist, published cull distance.
    public List<(System.Numerics.Vector3 Origin, float CullDist, float Published)> StaticModelsCullTightened { get; } = [];
    public int StaticModelsCullNotPositive { get; internal set; }
    // Baked placements (StaticModelsBaked) by the per-surface cull distance their sections publish (G6): the same
    // RetailCullDistance as an instance, written as WJ01 surfaces[].cullDistance. NotPositive: retail never draws
    // the placement, which a neutral cull distance cannot say, so its sections stay uncullable (0).
    public int StaticModelsBakedCulled { get; internal set; }
    public int StaticModelsBakedCullNotPositive { get; internal set; }
    // Instanced placements carrying their retail model lighting (G-B14j, WJ01 version 13 `lighting`;
    // T6LightGrid.SampleStaticModel), of which visibility byte 0 / 255, and without a probe cube image; the distinct
    // reflection probe cubes they name, and the light grid kind (coefficient / colour / black). Baked placements carry
    // none (WJ01 surfaces have no lighting member).
    public int StaticModelsLit { get; internal set; }
    public int StaticModelsLitVisibilityZero { get; internal set; }
    public int StaticModelsLitVisibilityOne { get; internal set; }
    public int StaticModelsLitWithoutCube { get; internal set; }
    public int StaticModelLightingCubes { get; internal set; }
    public string StaticModelLightingGrid { get; internal set; } = "";
    // Distinct XModels extracted (each once), their drawn sections and vertices, and the skipped LOD 0 surfaces.
    public int StaticMeshes { get; internal set; }
    // Distinct XModels at least one instance places (the published static meshes).
    public int StaticMeshesPublished { get; internal set; }
    public int StaticMeshSections { get; internal set; }
    public int StaticMeshVertices { get; internal set; }
    public int StaticSurfacesSkippedCameraRegion { get; internal set; }
    public int StaticSurfacesSkippedQuantized { get; internal set; }
    public int StaticSurfacesSkippedNoVerts { get; internal set; }

    // Render: vertices whose decoded normal had zero length (left zero instead of normalised).
    public int ZeroLengthNormals { get; internal set; }
    // Render: NaN half texture coordinate components decoded as 0 (see T6WorldGeometry.DecodeTexCoord).
    public int NaNTexCoords { get; internal set; }

    // Collision: world BSP (clipMap_t.nodes -> cLeaf_s), every contents class.
    public int CollisionLeafsReached { get; internal set; }
    public int CollisionPartitions { get; internal set; }
    public int CollisionTerrainTriangles { get; internal set; }
    public int CollisionTerrainWalkableEdges { get; internal set; }
    public int CollisionTerrainDegenerate { get; internal set; }
    public int CollisionBrushes { get; internal set; }
    public int CollisionBrushTriangles { get; internal set; }
    public int CollisionBrushDegenerate { get; internal set; }
    public int CollisionBrushesEmpty { get; internal set; }
    public int CollisionBrushesWithoutVerts { get; internal set; }
    public int CollisionBrushVerts { get; internal set; }
    public int CollisionBrushVertsNotOnHull { get; internal set; }
    // Brushes published as convex hulls, their faces, and the faces no brush plane holds (they take the brush's
    // get_material_from_brush flags); flat brushes (no volume) published as their faces' triangles.
    public int CollisionBrushHulls { get; internal set; }
    public int CollisionHullFaces { get; internal set; }
    public int CollisionHullFacesWithoutPlane { get; internal set; }
    public int CollisionBrushesFlat { get; internal set; }

    // Default stubs (DB_CreateDefaultEntry copies of the type's default asset standing in for an asset no loaded zone
    // defines) the world draws with: static-model XModels and surface materials, by name.
    public SortedSet<string> DefaultModels { get; } = new(StringComparer.OrdinalIgnoreCase);
    public SortedSet<string> DefaultMaterials { get; } = new(StringComparer.OrdinalIgnoreCase);

    // Sky: why GfxWorld.skyBoxModel could not be published as the world sky (null when it was, or when there is none).
    public string? SkyUnsupported { get; internal set; }

    // Primary lights: GfxWorld.primaryLightCount (slot 0 and the sun included), the published lights, and one
    // PORT-OMITTED line per light retail draws that WJ01 cannot express (T6WorldLights).
    public int PrimaryLightCount { get; internal set; }
    public int SunPrimaryLightIndex { get; internal set; }
    public int PrimaryLightsPublished { get; internal set; }
    public List<string> PrimaryLightsOmitted { get; } = [];
    // G8 per-surface light assignment (T6PrimaryLightAssignment): how many emitted world surfaces, instanced static
    // models and baked static-model placements (one per placement, not per section) have each retail primary light class
    // (none / sun / explicit / omitted / out of range), and one PORT-OMITTED line per omitted light a surface named.
    public T6PrimaryLightClassCounts WorldSurfacePrimaryLights { get; } = new();
    public T6PrimaryLightClassCounts StaticInstancePrimaryLights { get; } = new();
    public T6PrimaryLightClassCounts StaticBakedPrimaryLights { get; } = new();
    public List<string> PrimaryLightAssignmentOmitted { get; } = [];

    // Entities: clipMap_t.mapEnts entity string.
    public int EntitiesParsed { get; internal set; }
    public int SpawnEntities { get; internal set; }
    public string PlayerStartSource { get; internal set; } = "";
}
