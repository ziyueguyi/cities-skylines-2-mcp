using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Agents;
using Game.Areas;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace CS2MCP
{
    /// <summary>
    /// Cities: Skylines II 1.7 ("Park Adventures") support:
    /// - fences (FencePrefab / NetFencePrefab, including road-parallel placement with a gap)
    /// - activity locations and activity diverts (props with activity points, citizens stopping along the way)
    /// - leisure districts, city leisure statistics and leisure type progression
    /// All reads are ECS queries; all writes go through the existing headless tool pipelines.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private EntityQuery m_FencePrefabQuery;
        private bool m_FencePrefabQueryCreated;
        private EntityQuery m_NetFencePrefabQuery;
        private bool m_NetFencePrefabQueryCreated;
        private EntityQuery m_PlacedFenceQuery;
        private bool m_PlacedFenceQueryCreated;
        private EntityQuery m_ActivityPropPrefabQuery;
        private bool m_ActivityPropPrefabQueryCreated;
        private EntityQuery m_AllPrefabQuery;
        private bool m_AllPrefabQueryCreated;
        private EntityQuery m_ActivityLocationQuery;
        private bool m_ActivityLocationQueryCreated;
        private EntityQuery m_ConnectedActivityLocationQuery;
        private bool m_ConnectedActivityLocationQueryCreated;
        private EntityQuery m_DivertQuery;
        private bool m_DivertQueryCreated;
        private EntityQuery m_EngagedInActivityQuery;
        private bool m_EngagedInActivityQueryCreated;
        private EntityQuery m_LeisureDistrictQuery;
        private bool m_LeisureDistrictQueryCreated;

        private EntityQuery GetOrCreateQuery(ref EntityQuery cached, ref bool created, params ComponentType[] types)
        {
            if (!created)
            {
                cached = EntityManager.CreateEntityQuery(types);
                created = true;
            }
            return cached;
        }

        private EntityQuery GetOrCreateQuery(ref EntityQuery cached, ref bool created, EntityQueryDesc desc)
        {
            if (!created)
            {
                cached = EntityManager.CreateEntityQuery(desc);
                created = true;
            }
            return cached;
        }

        private EntityQuery FencePrefabQuery => GetOrCreateQuery(ref m_FencePrefabQuery, ref m_FencePrefabQueryCreated,
            ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<FenceData>());

        private EntityQuery NetFencePrefabQuery => GetOrCreateQuery(ref m_NetFencePrefabQuery, ref m_NetFencePrefabQueryCreated,
            ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<NetFenceData>());

        private EntityQuery PlacedFenceQuery => GetOrCreateQuery(ref m_PlacedFenceQuery, ref m_PlacedFenceQueryCreated, new EntityQueryDesc
        {
            All = new[]
            {
                ComponentType.ReadOnly<Edge>(),
                ComponentType.ReadOnly<Curve>(),
                ComponentType.ReadOnly<PrefabRef>(),
            },
            None = new[]
            {
                ComponentType.ReadOnly<Temp>(),
                ComponentType.ReadOnly<Deleted>(),
                ComponentType.ReadOnly<Owner>(),
            },
        });

        private EntityQuery ActivityPropPrefabQuery => GetOrCreateQuery(ref m_ActivityPropPrefabQuery, ref m_ActivityPropPrefabQueryCreated,
            ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<ActivityPropData>());

        private EntityQuery AllPrefabQuery => GetOrCreateQuery(ref m_AllPrefabQuery, ref m_AllPrefabQueryCreated,
            ComponentType.ReadOnly<PrefabData>());

        private EntityQuery ActivityLocationQuery => GetOrCreateQuery(ref m_ActivityLocationQuery, ref m_ActivityLocationQueryCreated, new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<Game.Objects.ActivityLocation>() },
            None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() },
        });

        private EntityQuery ConnectedActivityLocationQuery => GetOrCreateQuery(ref m_ConnectedActivityLocationQuery, ref m_ConnectedActivityLocationQueryCreated, new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<Game.Objects.ConnectedActivityLocation>() },
            None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() },
        });

        private EntityQuery DivertQuery => GetOrCreateQuery(ref m_DivertQuery, ref m_DivertQueryCreated, new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<Game.Creatures.Divert>() },
            None = new[] { ComponentType.ReadOnly<Deleted>() },
        });

        private EntityQuery EngagedInActivityQuery => GetOrCreateQuery(ref m_EngagedInActivityQuery, ref m_EngagedInActivityQueryCreated, new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<Game.Citizens.EngagedInActivity>() },
            None = new[] { ComponentType.ReadOnly<Deleted>() },
        });

        private EntityQuery LeisureDistrictQuery => GetOrCreateQuery(ref m_LeisureDistrictQuery, ref m_LeisureDistrictQueryCreated, new EntityQueryDesc
        {
            All = new[]
            {
                ComponentType.ReadOnly<Game.Areas.District>(),
                ComponentType.ReadOnly<Game.Areas.LeisureDistrict>(),
            },
            None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() },
        });

        // ---------------------------------------------------------------------
        // Fences
        // ---------------------------------------------------------------------

        private static bool IsFencePrefab(EntityManager em, Entity entity)
        {
            return em.HasComponent<FenceData>(entity) || em.HasComponent<NetFenceData>(entity);
        }

        private BridgeResponse ListFencePrefabs(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            request.Query.TryGetValue("query", out string search);
            int limit = request.TryGetInt("limit", out int rawLimit) ? math.clamp(rawLimit, 1, 200) : 100;
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            var results = new List<object>();
            int total = 0;

            foreach (EntityQuery query in new[] { FencePrefabQuery, NetFencePrefabQuery })
            {
                using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity entity in entities)
                    {
                        PrefabBase prefab = prefabSystem.GetPrefab<PrefabBase>(entity);
                        if (prefab == null || (!string.IsNullOrEmpty(search)
                            && prefab.name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0))
                        {
                            continue;
                        }
                        total++;
                        if (results.Count >= limit)
                        {
                            continue;
                        }
                        float? width = EntityManager.HasComponent<NetGeometryData>(entity)
                            ? EntityManager.GetComponentData<NetGeometryData>(entity).m_DefaultWidth
                            : (float?)null;
                        results.Add(new
                        {
                            name = prefab.name,
                            type = EntityManager.HasComponent<NetFenceData>(entity) ? "NetFencePrefab" : "FencePrefab",
                            locked = IsLocked(entity),
                            width,
                        });
                    }
                }
            }

            return BridgeResponse.Json(new
            {
                total,
                returned = results.Count,
                note = "place with cs2_build_fence (along a road or between two points); fences are network prefabs (1.7)",
                fences = results,
            });
        }

        private BridgeResponse ListPlacedFences(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            int limit = request.TryGetInt("limit", out int rawLimit) ? math.clamp(rawLimit, 1, 500) : 100;
            bool hasCenter = request.TryGetFloat("x", out float x) & request.TryGetFloat("z", out float z);
            float radius = request.TryGetFloat("radius", out float rawRadius) ? math.max(rawRadius, 1f) : 250f;
            float2 center = new float2(x, z);
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            var results = new List<object>();
            int total = 0;

            using (NativeArray<Entity> entities = PlacedFenceQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    Entity prefabEntity = EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab;
                    if (!IsFencePrefab(EntityManager, prefabEntity))
                    {
                        continue;
                    }
                    Curve curve = EntityManager.GetComponentData<Curve>(entity);
                    float2 midpoint = (curve.m_Bezier.a.xz + curve.m_Bezier.d.xz) * 0.5f;
                    if (hasCenter && math.distance(midpoint, center) > radius)
                    {
                        continue;
                    }
                    if (results.Count >= limit)
                    {
                        total++;
                        continue;
                    }
                    total++;
                    results.Add(new
                    {
                        entity = new { index = entity.Index, version = entity.Version },
                        prefab = prefabSystem.GetPrefab<PrefabBase>(prefabEntity)?.name,
                        type = EntityManager.HasComponent<NetFenceData>(prefabEntity) ? "NetFencePrefab" : "FencePrefab",
                        start = new { x = curve.m_Bezier.a.x, y = curve.m_Bezier.a.y, z = curve.m_Bezier.a.z },
                        end = new { x = curve.m_Bezier.d.x, y = curve.m_Bezier.d.y, z = curve.m_Bezier.d.z },
                        length = curve.m_Length,
                    });
                }
            }

            return BridgeResponse.Json(new
            {
                totalMatches = total,
                returned = results.Count,
                note = "one entry per placed fence segment; use entity index:version with cs2_demolish",
                fences = results,
            });
        }

        /// <summary>
        /// Build a 1.7 fence either parallel to a road (with side/gap/t1/t2) or
        /// between two points. Uses BridgeRoadToolSystem's native network build
        /// pipeline so validation, cost and terrain adjustment match the game.
        /// </summary>
        private BridgeResponse BuildFence(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }

            Entity fencePrefabEntity = Entity.Null;
            PrefabBase fencePrefab = null;
            if (request.Query.TryGetValue("prefab", out string prefabName) && !string.IsNullOrEmpty(prefabName))
            {
                if (!TryFindFirstFencePrefab(prefabName, out fencePrefabEntity, out fencePrefab))
                {
                    return BridgeResponse.Error(404, $"unknown fence prefab '{prefabName}' (see cs2_list_fence_prefabs)");
                }
                if (IsLocked(fencePrefabEntity) && !IsForced(request))
                {
                    return BridgeResponse.Error(409,
                        $"fence '{fencePrefab.name}' is locked (milestone not reached); pass force=true to build anyway");
                }
            }

            float3 start;
            float3 mid;
            float3 end;
            float fenceWidth = EntityManager.HasComponent<NetGeometryData>(fencePrefabEntity)
                ? EntityManager.GetComponentData<NetGeometryData>(fencePrefabEntity).m_DefaultWidth
                : 0f;
            string placement;

            if (request.Query.TryGetValue("road", out string rawRoad))
            {
                if (!TryParseEntityRef(rawRoad, out Entity road)
                    || !EntityManager.Exists(road)
                    || !EntityManager.HasComponent<Curve>(road)
                    || !EntityManager.HasComponent<Edge>(road))
                {
                    return BridgeResponse.Error(400, "provide ?road=index:version of a road segment (cs2_road_graph)");
                }
                if (fencePrefabEntity == Entity.Null
                    && !TryFindFirstFencePrefab(null, out fencePrefabEntity, out fencePrefab))
                {
                    return BridgeResponse.Error(404, "no unlocked fence prefab found; pass ?prefab=<name from cs2_list_fence_prefabs>");
                }
                if (IsLocked(fencePrefabEntity) && !IsForced(request))
                {
                    return BridgeResponse.Error(409,
                        $"fence '{fencePrefab.name}' is locked; pass force=true to build anyway");
                }
                fenceWidth = EntityManager.HasComponent<NetGeometryData>(fencePrefabEntity)
                    ? EntityManager.GetComponentData<NetGeometryData>(fencePrefabEntity).m_DefaultWidth
                    : 0f;

                string side = request.Query.TryGetValue("side", out string rawSide)
                    ? rawSide.ToLowerInvariant()
                    : "right";
                bool left = side == "left";
                if (!left && side != "right")
                {
                    return BridgeResponse.Error(400, "provide ?side=left|right (as seen driving from the segment's start to its end)");
                }
                float t1 = request.TryGetFloat("t1", out float rawT1) ? math.clamp(rawT1, 0f, 0.98f) : 0f;
                float t2 = request.TryGetFloat("t2", out float rawT2) ? math.clamp(rawT2, 0.02f, 1f) : 1f;
                if (t2 - t1 < 0.02f)
                {
                    return BridgeResponse.Error(400, "t2 must be at least 0.02 greater than t1");
                }
                float gap = request.TryGetFloat("gap", out float rawGap) ? math.clamp(rawGap, 0f, 30f) : 0.5f;

                Entity roadPrefab = EntityManager.GetComponentData<PrefabRef>(road).m_Prefab;
                float roadWidth = EntityManager.HasComponent<NetGeometryData>(roadPrefab)
                    ? EntityManager.GetComponentData<NetGeometryData>(roadPrefab).m_DefaultWidth
                    : 16f;
                float offset = roadWidth * 0.5f + fenceWidth * 0.5f + gap;
                Bezier4x3 roadCurve = EntityManager.GetComponentData<Curve>(road).m_Bezier;
                float tm = (t1 + t2) * 0.5f;
                start = OffsetAlongCurve(roadCurve, t1, left, offset);
                mid = OffsetAlongCurve(roadCurve, tm, left, offset);
                end = OffsetAlongCurve(roadCurve, t2, left, offset);
                placement = $"parallel to road {rawRoad} ({side}, gap={gap:F1}m, t={t1:F2}..{t2:F2})";
            }
            else if (request.TryGetFloat("x1", out float x1) & request.TryGetFloat("z1", out float z1)
                & request.TryGetFloat("x2", out float x2) & request.TryGetFloat("z2", out float z2))
            {
                if (fencePrefabEntity == Entity.Null
                    && !TryFindFirstFencePrefab(null, out fencePrefabEntity, out fencePrefab))
                {
                    return BridgeResponse.Error(404, "no unlocked fence prefab found; pass ?prefab=<name from cs2_list_fence_prefabs>");
                }
                if (IsLocked(fencePrefabEntity) && !IsForced(request))
                {
                    return BridgeResponse.Error(409,
                        $"fence '{fencePrefab.name}' is locked; pass force=true to build anyway");
                }
                TerrainHeightData heightData = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData();
                start = new float3(x1, 0f, z1);
                end = new float3(x2, 0f, z2);
                start.y = TerrainUtils.SampleHeight(ref heightData, start);
                end.y = TerrainUtils.SampleHeight(ref heightData, end);
                mid = (start + end) * 0.5f;
                mid.y = TerrainUtils.SampleHeight(ref heightData, mid);
                placement = "free endpoints";
            }
            else
            {
                return BridgeResponse.Error(400,
                    "provide either ?road=index:version&side=left|right&gap=0.5&t1=0&t2=1 " +
                    "or ?x1=&z1=&x2=&z2= (optional ?prefab=<fence name>)");
            }

            float length = math.distance(start.xz, end.xz);
            if (length < 4f || length > 1500f)
            {
                return BridgeResponse.Error(400, $"fence length is {length:F0}m; must be 4-1500m");
            }
            Bezier4x3 curve = new Bezier4x3(start, start + (mid - start) * (2f / 3f), end + (mid - end) * (2f / 3f), end);

            if (request.TryGetBool("dryRun", out bool dryRun) && dryRun)
            {
                return BridgeResponse.Json(new
                {
                    dryRun = true,
                    prefab = fencePrefab.name,
                    placement,
                    start = new { x = start.x, y = start.y, z = start.z },
                    end = new { x = end.x, y = end.y, z = end.z },
                    length,
                    note = "preview only; nothing was built; game validation runs on apply",
                });
            }
            if (TransitToolsBusy(out error))
            {
                return error;
            }
            var buildStart = new BridgeRoadToolSystem.BuildEnd { Entity = Entity.Null, Position = start, Elevation = 0f };
            var buildEnd = new BridgeRoadToolSystem.BuildEnd { Entity = Entity.Null, Position = end, Elevation = 0f };
            BridgeRoadToolSystem tool = World.GetOrCreateSystemManaged<BridgeRoadToolSystem>();
            if (!tool.TryQueueBuild(fencePrefabEntity, fencePrefab, buildStart, buildEnd, curve, request))
            {
                return BridgeResponse.Error(409, "another network build operation is in progress, retry shortly");
            }
            return null;
        }

        private bool TryFindFirstFencePrefab(string name, out Entity prefabEntity, out PrefabBase prefab)
        {
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            foreach (EntityQuery query in new[] { FencePrefabQuery, NetFencePrefabQuery })
            {
                using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity entity in entities)
                    {
                        PrefabBase candidate = prefabSystem.GetPrefab<PrefabBase>(entity);
                        if (candidate == null)
                        {
                            continue;
                        }
                        if (name != null)
                        {
                            if (string.Equals(candidate.name, name, StringComparison.OrdinalIgnoreCase))
                            {
                                prefabEntity = entity;
                                prefab = candidate;
                                return true;
                            }
                        }
                        else if (!IsLocked(entity))
                        {
                            prefabEntity = entity;
                            prefab = candidate;
                            return true;
                        }
                    }
                }
            }
            prefabEntity = Entity.Null;
            prefab = null;
            return false;
        }

        private static float3 OffsetAlongCurve(Bezier4x3 curve, float t, bool left, float offset)
        {
            float3 p = MathUtils.Position(curve, t);
            float2 tangent = math.normalizesafe(MathUtils.Tangent(curve, t).xz);
            float2 normal = left ? new float2(-tangent.y, tangent.x) : new float2(tangent.y, -tangent.x);
            p.xz += normal * offset;
            return p;
        }

        // ---------------------------------------------------------------------
        // Activity locations / activity diverts (1.7 "Activity Diverts")
        // ---------------------------------------------------------------------

        private static List<string> ActivityTypesFromMask(uint mask)
        {
            var result = new List<string>();
            foreach (ActivityType type in Enum.GetValues(typeof(ActivityType)))
            {
                int index = (int)type;
                if (index >= 0 && index < 32 && (mask & (1u << index)) != 0)
                {
                    result.Add(type.ToString());
                }
            }
            return result;
        }

        private static uint MaskOf(ActivityMask mask)
        {
            return mask.m_Mask;
        }

        private List<string> ActivityTypesOfPrefab(Entity prefabEntity)
        {
            uint mask = 0;
            if (EntityManager.HasComponent<ActivityLocationData>(prefabEntity))
            {
                mask |= MaskOf(EntityManager.GetComponentData<ActivityLocationData>(prefabEntity).m_ActivityMask);
            }
            if (EntityManager.HasComponent<ActivityPropData>(prefabEntity))
            {
                mask |= MaskOf(EntityManager.GetComponentData<ActivityPropData>(prefabEntity).m_ActivityMask);
            }
            if (EntityManager.HasBuffer<ActivityLocationElement>(prefabEntity))
            {
                DynamicBuffer<ActivityLocationElement> elements = EntityManager.GetBuffer<ActivityLocationElement>(prefabEntity, true);
                for (int i = 0; i < elements.Length; i++)
                {
                    mask |= MaskOf(elements[i].m_ActivityMask);
                }
            }
            return ActivityTypesFromMask(mask);
        }

        private BridgeResponse ListActivityProps(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            request.Query.TryGetValue("query", out string search);
            int limit = request.TryGetInt("limit", out int rawLimit) ? math.clamp(rawLimit, 1, 200) : 80;
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            var results = new List<object>();
            int total = 0;

            using (NativeArray<Entity> entities = AllPrefabQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    bool isProp = EntityManager.HasComponent<ActivityPropData>(entity);
                    bool hasLocations = EntityManager.HasBuffer<ActivityLocationElement>(entity)
                        || EntityManager.HasComponent<ActivityLocationData>(entity);
                    if (!isProp && !hasLocations)
                    {
                        continue;
                    }
                    PrefabBase prefab = prefabSystem.GetPrefab<PrefabBase>(entity);
                    if (prefab == null || (!string.IsNullOrEmpty(search)
                        && prefab.name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0))
                    {
                        continue;
                    }
                    total++;
                    if (results.Count >= limit)
                    {
                        continue;
                    }
                    results.Add(new
                    {
                        name = prefab.name,
                        type = prefab.GetType().Name,
                        placeable = isProp,
                        locked = IsLocked(entity),
                        activities = ActivityTypesOfPrefab(entity),
                    });
                }
            }

            return BridgeResponse.Json(new
            {
                total,
                returned = results.Count,
                note = "placeable=true props can be placed with cs2_place_activity_prop; citizens divert to their activity points during trips (1.7)",
                props = results,
            });
        }

        private BridgeResponse PlaceActivityProp(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (!request.Query.TryGetValue("prefab", out string prefabName) || string.IsNullOrEmpty(prefabName))
            {
                return BridgeResponse.Error(400, "provide ?prefab=<name from cs2_list_activity_props>");
            }
            if (!request.TryGetFloat("x", out float x) || !request.TryGetFloat("z", out float z))
            {
                return BridgeResponse.Error(400, "provide ?x=&z= world coordinates");
            }
            Entity prefabEntity = Entity.Null;
            PrefabBase prefab = null;
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            using (NativeArray<Entity> entities = ActivityPropPrefabQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    PrefabBase candidate = prefabSystem.GetPrefab<PrefabBase>(entity);
                    if (candidate != null && string.Equals(candidate.name, prefabName, StringComparison.OrdinalIgnoreCase))
                    {
                        prefabEntity = entity;
                        prefab = candidate;
                        break;
                    }
                }
            }
            if (prefabEntity == Entity.Null)
            {
                return BridgeResponse.Error(404,
                    $"unknown placeable activity prop '{prefabName}' (see cs2_list_activity_props with placeable=true)");
            }
            if (IsLocked(prefabEntity) && !IsForced(request))
            {
                return BridgeResponse.Error(409,
                    $"prop '{prefab.name}' is locked (milestone not reached); pass force=true to place anyway");
            }

            float3 position = new float3(x, 0f, z);
            if (request.TryGetFloat("y", out float y))
            {
                position.y = y;
            }
            else
            {
                TerrainHeightData heightData = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData();
                position.y = TerrainUtils.SampleHeight(ref heightData, position);
            }
            request.TryGetFloat("rotation", out float rotationDegrees);
            quaternion rotation = quaternion.RotateY(math.radians(rotationDegrees));

            BridgeToolSystem tool = World.GetOrCreateSystemManaged<BridgeToolSystem>();
            if (!tool.TryQueuePlacement(prefabEntity, prefab, position, rotation, request))
            {
                return BridgeResponse.Error(409, "another build operation is in progress, retry shortly");
            }
            return null;
        }

        private BridgeResponse ListActivityLocations(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            int limit = request.TryGetInt("limit", out int rawLimit) ? math.clamp(rawLimit, 1, 300) : 100;
            bool hasCenter = request.TryGetFloat("x", out float x) & request.TryGetFloat("z", out float z);
            float radius = request.TryGetFloat("radius", out float rawRadius) ? math.max(rawRadius, 1f) : 250f;
            float2 center = new float2(x, z);
            bool activitiesOnly = request.TryGetBool("activitiesOnly", out bool rawOnly) && rawOnly;

            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            var results = new List<object>();
            int total = 0;

            using (NativeArray<Entity> entities = ActivityLocationQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!EntityManager.HasComponent<Transform>(entity))
                    {
                        continue;
                    }
                    float3 position = EntityManager.GetComponentData<Transform>(entity).m_Position;
                    if (hasCenter && math.distance(position.xz, center) > radius)
                    {
                        continue;
                    }
                    List<string> activities = null;
                    string prefabName = null;
                    if (EntityManager.HasComponent<PrefabRef>(entity))
                    {
                        Entity prefabEntity = EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab;
                        prefabName = prefabSystem.GetPrefab<PrefabBase>(prefabEntity)?.name;
                        activities = ActivityTypesOfPrefab(prefabEntity);
                    }
                    if (activitiesOnly && (activities == null || activities.Count == 0))
                    {
                        continue;
                    }
                    total++;
                    if (results.Count >= limit)
                    {
                        continue;
                    }
                    Entity parent = EntityManager.HasComponent<Attached>(entity)
                        ? EntityManager.GetComponentData<Attached>(entity).m_Parent
                        : Entity.Null;
                    results.Add(new
                    {
                        entity = new { index = entity.Index, version = entity.Version },
                        prefab = prefabName,
                        position = new { x = position.x, y = position.y, z = position.z },
                        activities = activities ?? new List<string>(),
                        parent = parent == Entity.Null ? null : new { index = parent.Index, version = parent.Version },
                        connected = EntityManager.HasComponent<Game.Objects.ConnectedActivityLocation>(entity),
                    });
                }
            }

            return BridgeResponse.Json(new
            {
                total,
                returned = results.Count,
                connectedLocationEntities = ConnectedActivityLocationQuery.CalculateEntityCount(),
                note = "activity points generated by 1.7 props with ActivityLocationElement; connectedLocationEntities counts entities linked to an activity location",
                locations = results,
            });
        }

        private BridgeResponse GetActivityDiverts(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            int limit = request.TryGetInt("limit", out int rawLimit) ? math.clamp(rawLimit, 1, 50) : 10;
            var byPurpose = new Dictionary<string, int>();
            var byTargetKind = new Dictionary<string, int>();
            var samples = new List<object>();
            int total = DivertQuery.CalculateEntityCount();

            using (NativeArray<Entity> entities = DivertQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    Game.Creatures.Divert divert = EntityManager.GetComponentData<Game.Creatures.Divert>(entity);
                    string purpose = divert.m_Purpose.ToString();
                    byPurpose.TryGetValue(purpose, out int purposeCount);
                    byPurpose[purpose] = purposeCount + 1;

                    string targetKind = !EntityManager.Exists(divert.m_Target)
                        ? "None"
                        : EntityManager.HasComponent<Game.Objects.ActivityLocation>(divert.m_Target) ? "ActivityLocation"
                        : EntityManager.HasComponent<Edge>(divert.m_Target) ? "Edge"
                        : EntityManager.HasComponent<Game.Net.Node>(divert.m_Target) ? "Node"
                        : EntityManager.HasComponent<Game.Buildings.Building>(divert.m_Target) ? "Building"
                        : "Other";
                    byTargetKind.TryGetValue(targetKind, out int kindCount);
                    byTargetKind[targetKind] = kindCount + 1;

                    if (samples.Count < limit && EntityManager.HasComponent<Transform>(entity))
                    {
                        float3 position = EntityManager.GetComponentData<Transform>(entity).m_Position;
                        samples.Add(new
                        {
                            citizen = new { index = entity.Index, version = entity.Version },
                            purpose,
                            targetKind,
                            target = new { index = divert.m_Target.Index, version = divert.m_Target.Version },
                            position = new { x = position.x, y = position.y, z = position.z },
                        });
                    }
                }
            }

            return BridgeResponse.Json(new
            {
                divertingCitizens = total,
                engagedInActivity = EngagedInActivityQuery.CalculateEntityCount(),
                byPurpose,
                byTargetKind,
                samples,
                note = "counts increase while the simulation runs; residents on an activity divert (顺路停留) target an activity point along their trip",
            });
        }

        // ---------------------------------------------------------------------
        // Leisure system (1.7 rework)
        // ---------------------------------------------------------------------

        private Game.Areas.LeisureDistrictStatistic LatestStatistic(Entity entity)
        {
            if (EntityManager.HasBuffer<Game.Areas.LeisureDistrictStatistic>(entity))
            {
                DynamicBuffer<Game.Areas.LeisureDistrictStatistic> buffer =
                    EntityManager.GetBuffer<Game.Areas.LeisureDistrictStatistic>(entity, true);
                if (buffer.Length > 0)
                {
                    return buffer[buffer.Length - 1];
                }
            }
            return default;
        }

        private Game.Areas.LeisureDistrictReview LatestReview(Entity entity)
        {
            if (EntityManager.HasBuffer<Game.Areas.LeisureDistrictReview>(entity))
            {
                DynamicBuffer<Game.Areas.LeisureDistrictReview> buffer =
                    EntityManager.GetBuffer<Game.Areas.LeisureDistrictReview>(entity, true);
                if (buffer.Length > 0)
                {
                    return buffer[buffer.Length - 1];
                }
            }
            return default;
        }

        private BridgeResponse GetLeisureOverview(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            CityLeisureStatisticsSystem stats = World.GetOrCreateSystemManaged<CityLeisureStatisticsSystem>();
            LeisureContributionSystem contribution = World.GetOrCreateSystemManaged<LeisureContributionSystem>();
            var byType = new List<object>();
            for (int i = 0; i < (int)LeisureType.Count; i++)
            {
                LeisureType type = (LeisureType)i;
                LeisureExperienceBreakdown breakdown = stats.GetDailyExperienceBreakdown(type);
                byType.Add(new
                {
                    leisureType = type.ToString(),
                    appeal = breakdown.m_Appeal,
                    efficiency = breakdown.m_Efficiency,
                    rating = breakdown.m_Rating,
                    profitability = breakdown.m_Profitability,
                    policies = breakdown.m_Policies,
                });
            }

            var sources = new Dictionary<string, object>();
            foreach (LeisureContributionSource source in Enum.GetValues(typeof(LeisureContributionSource)))
            {
                if (source == LeisureContributionSource.Count)
                {
                    continue;
                }
                LeisureContribution c = contribution.GetSourceContribution(source);
                sources[source.ToString()] = new
                {
                    happiness = c.m_Happiness,
                    happinessPerResident = c.m_HappinessPerResident,
                    residents = c.m_Residents,
                    residentShare = c.m_ResidentShare,
                    visitQuality = c.m_VisitQuality,
                    share = c.m_Share,
                };
            }

            int districtCount = 0;
            int totalVisitors = 0;
            int totalCapacity = 0;
            int totalRevenue = 0;
            using (NativeArray<Entity> entities = LeisureDistrictQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    districtCount++;
                    Game.Areas.LeisureDistrictStatistic stat = LatestStatistic(entity);
                    totalVisitors += stat.m_Visitors;
                    totalCapacity += stat.m_Capacity;
                    totalRevenue += stat.m_Revenue;
                }
            }

            return BridgeResponse.Json(new
            {
                districtCount,
                totalVisitors,
                totalCapacity,
                totalRevenue,
                noLeisureHappiness = contribution.GetNoLeisureHappiness(),
                sources,
                byType,
                note = "1.7 leisure rework: daily experience breakdown per LeisureType, contribution sources and district totals; values refresh while the simulation runs",
            });
        }

        private BridgeResponse ListLeisureDistricts(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            int limit = request.TryGetInt("limit", out int rawLimit) ? math.clamp(rawLimit, 1, 200) : 100;
            Game.UI.NameSystem nameSystem = World.GetOrCreateSystemManaged<Game.UI.NameSystem>();
            var results = new List<object>();
            int total = 0;

            using (NativeArray<Entity> entities = LeisureDistrictQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    total++;
                    if (results.Count >= limit)
                    {
                        continue;
                    }
                    Game.Areas.LeisureDistrict leisure = EntityManager.GetComponentData<Game.Areas.LeisureDistrict>(entity);
                    Game.Areas.LeisureDistrictStatistic stat = LatestStatistic(entity);
                    Game.Areas.LeisureDistrictEconomy economy = EntityManager.HasComponent<Game.Areas.LeisureDistrictEconomy>(entity)
                        ? EntityManager.GetComponentData<Game.Areas.LeisureDistrictEconomy>(entity)
                        : default;
                    Game.Areas.LeisureDistrictReview review = LatestReview(entity);
                    Geometry geometry = EntityManager.HasComponent<Geometry>(entity)
                        ? EntityManager.GetComponentData<Geometry>(entity)
                        : default;

                    results.Add(new
                    {
                        district = new { index = entity.Index, version = entity.Version },
                        name = LabelOf(nameSystem, entity),
                        center = new { x = geometry.m_CenterPosition.x, z = geometry.m_CenterPosition.z },
                        visitors = stat.m_Visitors,
                        capacity = stat.m_Capacity,
                        averageRating = stat.m_AverageRating,
                        revenue = stat.m_Revenue,
                        maintenancePercentage = stat.m_MaintenancePercentage,
                        averageRawPoints = stat.m_AverageRawPoints,
                        averageEffectivePoints = stat.m_AverageEffectivePoints,
                        baseLeisurePoints = leisure.m_BaseLeisurePoints,
                        otherLeisurePoints = leisure.m_OtherLeisurePoints,
                        appealPoints = leisure.m_AppealPoints,
                        fairPrice = leisure.m_FairPrice,
                        totalEntryFees = leisure.m_TotalEntryFees,
                        providerCount = leisure.m_ProviderCount,
                        pointsPerVisit = leisure.m_PointsPerVisit,
                        visitLength = leisure.m_VisitLength,
                        buildings = new
                        {
                            zoo = leisure.m_ZooBuildingCount,
                            amusementPark = leisure.m_AmusementBuildingCount,
                            natureReserve = leisure.m_NatureBuildingCount,
                            cityPark = leisure.m_CityParkBuildingCount,
                        },
                        economy = new
                        {
                            ticketRevenue = economy.m_TicketRevenue,
                            staffExpense = economy.m_StaffExpense,
                            maintenanceExpense = economy.m_MaintenanceExpense,
                            landValueUpkeep = economy.m_LandValueUpkeep,
                            parkClosed = economy.m_ParkClosed,
                        },
                        reviewScore = review.m_Score,
                        reviewFlags = review.m_Flags.ToString(),
                    });
                }
            }

            return BridgeResponse.Json(new
            {
                total,
                returned = results.Count,
                note = "1.7 leisure districts (Park Adventures); use cs2_rename_district / cs2_delete_district for name and removal",
                districts = results,
            });
        }

        private BridgeResponse GetLeisureTypes(BridgeRequest request)
        {
            if (!TryGetCity(out Entity city, out BridgeResponse error))
            {
                return error;
            }
            var levels = new List<object>();
            if (EntityManager.HasBuffer<Game.City.LeisureTypeLevel>(city))
            {
                DynamicBuffer<Game.City.LeisureTypeLevel> buffer = EntityManager.GetBuffer<Game.City.LeisureTypeLevel>(city, true);
                for (int i = 0; i < buffer.Length; i++)
                {
                    Game.City.LeisureTypeLevel entry = buffer[i];
                    levels.Add(new
                    {
                        leisureType = entry.m_LeisureType.ToString(),
                        achievedLevel = entry.m_AchievedLevel,
                        totalExperience = entry.m_TotalExperience,
                    });
                }
            }
            return BridgeResponse.Json(new
            {
                levels,
                note = "1.7 leisure type levels and accumulated experience; values update as citizens visit leisure venues",
            });
        }
    }
}
