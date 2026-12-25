using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.Areas;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Events;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace CS2MCP
{
    /// <summary>
    /// Advanced diagnostics and planning endpoints for long-term city management.
    /// All reads use public ECS/system APIs; all writes reuse the existing native
    /// tool pipelines through the main-thread request handlers.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private EntityQuery m_ServiceCoverageQuery;
        private bool m_ServiceCoverageQueryCreated;
        private EntityQuery m_CoverageDataQuery;
        private bool m_CoverageDataQueryCreated;
        private EntityQuery m_DangerLevelQuery;
        private bool m_DangerLevelQueryCreated;
        private EntityQuery m_InDangerQuery;
        private bool m_InDangerQueryCreated;
        private EntityQuery m_MilestoneDataQuery;
        private bool m_MilestoneDataQueryCreated;

        private EntityQuery ServiceCoverageQuery => GetOrCreateQuery(ref m_ServiceCoverageQuery, ref m_ServiceCoverageQueryCreated,
            ComponentType.ReadOnly<Game.Net.ServiceCoverage>());

        private EntityQuery CoverageDataQuery => GetOrCreateQuery(ref m_CoverageDataQuery, ref m_CoverageDataQueryCreated,
            ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<CoverageData>());

        private EntityQuery DangerLevelQuery => GetOrCreateQuery(ref m_DangerLevelQuery, ref m_DangerLevelQueryCreated,
            ComponentType.ReadOnly<Game.City.DangerLevel>());

        private EntityQuery InDangerQuery => GetOrCreateQuery(ref m_InDangerQuery, ref m_InDangerQueryCreated,
            ComponentType.ReadOnly<Game.Events.InDanger>());

        private EntityQuery MilestoneDataQuery => GetOrCreateQuery(ref m_MilestoneDataQuery, ref m_MilestoneDataQueryCreated,
            ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<MilestoneData>());

        private static long Stat(CityStatisticsSystem stats, StatisticType type, int parameter = 0)
        {
            try { return stats.GetStatisticValueLong(type, parameter); }
            catch { return 0; }
        }

        private static JObject ParseJson(BridgeResponse response)
        {
            if (response == null || response.Body == null || response.Body.Length == 0)
            {
                return null;
            }
            try { return JObject.Parse(System.Text.Encoding.UTF8.GetString(response.Body)); }
            catch { return null; }
        }

        // ---------------------------------------------------------------------
        // P0: fence diagnostics and power-line linking
        // ---------------------------------------------------------------------

        private BridgeResponse DiagnoseFence(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            float2 a, b;
            if (request.Query.TryGetValue("road", out string rawRoad)
                && TryParseEntityRef(rawRoad, out Entity road)
                && EntityManager.Exists(road)
                && EntityManager.HasComponent<Curve>(road))
            {
                Bezier4x3 curve = EntityManager.GetComponentData<Curve>(road).m_Bezier;
                a = curve.a.xz;
                b = curve.d.xz;
            }
            else if (request.TryGetFloat("x1", out float x1) && request.TryGetFloat("z1", out float z1)
                && request.TryGetFloat("x2", out float x2) && request.TryGetFloat("z2", out float z2))
            {
                a = new float2(x1, z1);
                b = new float2(x2, z2);
            }
            else
            {
                return BridgeResponse.Error(400, "provide ?road=index:version or ?x1=&z1=&x2=&z2=");
            }

            TerrainHeightData heightData = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData(true);
            int steps = 8;
            float minH = float.MaxValue;
            float maxH = float.MinValue;
            float maxSlopeDeg = 0f;
            float prevH = TerrainUtils.SampleHeight(ref heightData, new float3(a.x, 0f, a.y));
            float stepLen = math.distance(a, b) / steps;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float2 p = math.lerp(a, b, t);
                float h = TerrainUtils.SampleHeight(ref heightData, new float3(p.x, 0f, p.y));
                minH = math.min(minH, h);
                maxH = math.max(maxH, h);
                if (i > 0 && stepLen > 0.01f)
                {
                    maxSlopeDeg = math.max(maxSlopeDeg, math.degrees(math.atan2(math.abs(h - prevH), stepLen)));
                }
                prevH = h;
            }

            float2 mid = (a + b) * 0.5f;
            request.Query["x"] = mid.x.ToString(System.Globalization.CultureInfo.InvariantCulture);
            request.Query["z"] = mid.y.ToString(System.Globalization.CultureInfo.InvariantCulture);
            request.Query["radius"] = math.max(40f, math.distance(a, b) * 0.75f).ToString(System.Globalization.CultureInfo.InvariantCulture);
            JObject nearby = ParseJson(BuildingsNear(request));
            int nearbyCount = nearby != null && nearby["buildings"] is JArray arr ? arr.Count : 0;

            bool gentle = maxSlopeDeg < 18f;
            return BridgeResponse.Json(new
            {
                from = new { x = a.x, z = a.y },
                to = new { x = b.x, z = b.y },
                length = math.distance(a, b),
                heightMin = minH,
                heightMax = maxH,
                maxSlopeDegrees = maxSlopeDeg,
                nearbyBuildings = nearbyCount,
                canPlace = gentle,
                suggestion = gentle
                    ? "slope is gentle; use dryRun=true on cs2_build_fence and increase gap if OverlapExisting is reported"
                    : "slope exceeds the fence network limit (~18 degrees); split into shorter segments or choose another alignment",
            });
        }

        private BridgeResponse LinkPowerLine(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (!request.TryGetFloat("x1", out float x1) || !request.TryGetFloat("z1", out float z1)
                || !request.TryGetFloat("x2", out float x2) || !request.TryGetFloat("z2", out float z2))
            {
                return BridgeResponse.Error(400, "provide ?x1=&z1=&x2=&z2= for the two high-voltage line ends");
            }

            float[] snaps = { 0f, 8f, 20f, 35f, 50f };
            float[,] elevations = { { 0f, 0f }, { 12f, 12f }, { 25f, 25f } };
            var attempts = new List<object>();
            int tried = 0;

            for (int s = 0; s < snaps.Length; s++)
            {
                for (int e = 0; e < elevations.GetLength(0); e++)
                {
                    tried++;
                    var candidate = new BridgeRequest
                    {
                        Method = request.Method,
                        Path = "/build/road/connect",
                        Host = request.Host,
                        Origin = request.Origin,
                        Token = request.Token,
                        Body = request.Body,
                    };
                    foreach (KeyValuePair<string, string> kv in request.Query)
                    {
                        candidate.Query[kv.Key] = kv.Value;
                    }
                    candidate.Query["prefab"] = request.Query.TryGetValue("prefab", out string pref)
                        ? pref : "High-voltage Line";
                    candidate.Query["x1"] = x1.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    candidate.Query["z1"] = z1.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    candidate.Query["x2"] = x2.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    candidate.Query["z2"] = z2.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    candidate.Query["snap"] = snaps[s].ToString(System.Globalization.CultureInfo.InvariantCulture);
                    candidate.Query["e1"] = elevations[e, 0].ToString(System.Globalization.CultureInfo.InvariantCulture);
                    candidate.Query["e2"] = elevations[e, 1].ToString(System.Globalization.CultureInfo.InvariantCulture);
                    candidate.Query["dryRun"] = "true";

                    // Probe first: never queue a line that would hang in the air.
                    // Both ends must snap to the existing grid (a wire, pole or transformer).
                    BridgeResponse probe = ConnectRoad(candidate);
                    JObject probeJson = ParseJson(probe);
                    bool snappedStart = probeJson?["snappedStart"]?.Value<bool>() ?? false;
                    bool snappedEnd = probeJson?["snappedEnd"]?.Value<bool>() ?? false;
                    if (probe.Status != 200 || (!snappedStart && !snappedEnd))
                    {
                        attempts.Add(new
                        {
                            snap = snaps[s],
                            e1 = elevations[e, 0],
                            e2 = elevations[e, 1],
                            skipped = true,
                            snappedStart,
                            snappedEnd,
                            reason = probe.Status != 200
                                ? (probeJson != null && probeJson["error"] != null
                                    ? probeJson["error"].ToString()
                                    : $"probe failed with HTTP {probe.Status}")
                                : "neither end snaps to the grid; aim one end at an existing wire, pole or transformer",
                        });
                        continue;
                    }

                    candidate.Query["dryRun"] = "false";
                    BridgeResponse result = ConnectRoad(candidate);
                    if (result == null)
                    {
                        // ConnectRoad queued the build and the road tool system will
                        // complete the candidate request asynchronously. We cannot
                        // block here (both run on the game main thread), so report
                        // the submission and let callers verify the outcome.
                        return BridgeResponse.Json(new
                        {
                            connected = true,
                            queued = true,
                            attempts = tried,
                            snap = snaps[s],
                            e1 = elevations[e, 0],
                            e2 = elevations[e, 1],
                            note = "high-voltage line build was queued; verify with cs2_utility_plan or cs2_notifications",
                        });
                    }
                    JObject parsed = ParseJson(result);
                    if (result.Status == 200 && (parsed == null || parsed["error"] == null))
                    {
                        return BridgeResponse.Json(new
                        {
                            connected = true,
                            attempts = tried,
                            snap = snaps[s],
                            e1 = elevations[e, 0],
                            e2 = elevations[e, 1],
                            result = parsed,
                        });
                    }
                    attempts.Add(new
                    {
                        snap = snaps[s],
                        e1 = elevations[e, 0],
                        e2 = elevations[e, 1],
                        error = parsed != null && parsed["error"] != null ? parsed["error"].ToString() : result.Status.ToString(),
                    });
                }
            }
            return BridgeResponse.Json(new
            {
                connected = false,
                attempts = tried,
                note = "no candidate connected: at least one end must snap to the existing grid " +
                       "(a wire, pole or transformer). Aim an end at the equipment shown " +
                       "by the Powerline Not Connected warning targets; the other end may land " +
                       "on a building, which the game connects automatically.",
                errors = attempts,
            });
        }

        // ---------------------------------------------------------------------
        // P1: service coverage, safety, milestones, finance, tourism
        // ---------------------------------------------------------------------

        private BridgeResponse GetServiceCoverage(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            var byService = new Dictionary<string, object>();
            for (int i = 0; i < (int)CoverageService.Count; i++)
            {
                string name = ((CoverageService)i).ToString();
                int facilityTypes = 0;
                double totalCapacity = 0;
                double maxRange = 0;
                double totalMagnitude = 0;
                int nodeCount = 0;
                double coveredSum = 0;

                using (NativeArray<Entity> prefabs = CoverageDataQuery.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity entity in prefabs)
                    {
                        CoverageData data = EntityManager.GetComponentData<CoverageData>(entity);
                        if ((int)data.m_Service != i)
                        {
                            continue;
                        }
                        facilityTypes++;
                        totalCapacity += data.m_Capacity;
                        totalMagnitude += data.m_Magnitude;
                        maxRange = math.max(maxRange, data.m_Range);
                    }
                }
                using (NativeArray<Entity> nodes = ServiceCoverageQuery.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity entity in nodes)
                    {
                        if (!EntityManager.HasBuffer<Game.Net.ServiceCoverage>(entity))
                        {
                            continue;
                        }
                        DynamicBuffer<Game.Net.ServiceCoverage> buf = EntityManager.GetBuffer<Game.Net.ServiceCoverage>(entity, true);
                        if (i >= buf.Length)
                        {
                            continue;
                        }
                        nodeCount++;
                        coveredSum += buf[i].m_Coverage.x;
                    }
                }
                byService[name] = new
                {
                    facilityTypes,
                    totalCapacity = Math.Round(totalCapacity, 2),
                    maxRange = Math.Round(maxRange, 2),
                    totalMagnitude = Math.Round(totalMagnitude, 2),
                    coveredNodes = nodeCount,
                    averageCoverage = nodeCount > 0 ? Math.Round(coveredSum / nodeCount, 3) : 0,
                };
            }
            return BridgeResponse.Json(new
            {
                byService,
                note = "facilityTypes/totalCapacity/maxRange come from CoverageData prefabs; " +
                       "coveredNodes/averageCoverage aggregate the game's ServiceCoverage buffer on network nodes",
            });
        }

        private BridgeResponse GetSafety(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            CityStatisticsSystem stats = World.GetOrCreateSystemManaged<CityStatisticsSystem>();
            float maxDanger = 0f;
            float sumDanger = 0f;
            int dangerEntities = 0;
            using (NativeArray<Entity> entities = DangerLevelQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    float level = EntityManager.GetComponentData<Game.City.DangerLevel>(entity).m_DangerLevel;
                    maxDanger = math.max(maxDanger, level);
                    sumDanger += level;
                    dangerEntities++;
                }
            }
            int inDangerCount = InDangerQuery.CalculateEntityCount();
            return BridgeResponse.Json(new
            {
                dangerLevelMax = maxDanger,
                dangerLevelAverage = dangerEntities > 0 ? sumDanger / dangerEntities : 0f,
                entitiesInDanger = inDangerCount,
                statistics = new
                {
                    crimeRate = Stat(stats, StatisticType.CrimeRate),
                    crimeCount = Stat(stats, StatisticType.CrimeCount),
                    escapedArrests = Stat(stats, StatisticType.EscapedArrestCount),
                    homelessCount = Stat(stats, StatisticType.HomelessCount),
                    wellbeingLevel = Stat(stats, StatisticType.WellbeingLevel),
                    healthLevel = Stat(stats, StatisticType.HealthLevel),
                    deathRate = Stat(stats, StatisticType.DeathRate),
                },
                note = "crime/wellbeing statistics refresh while the simulation runs",
            });
        }

        private BridgeResponse GetMilestones(BridgeRequest request)
        {
            if (!TryGetCity(out Entity city, out BridgeResponse error))
            {
                return error;
            }
            int achieved = EntityManager.HasComponent<MilestoneLevel>(city)
                ? EntityManager.GetComponentData<MilestoneLevel>(city).m_AchievedMilestone
                : -1;
            int xp = World.GetOrCreateSystemManaged<CitySystem>().XP;
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            var items = new List<KeyValuePair<int, object>>();
            using (NativeArray<Entity> entities = MilestoneDataQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    MilestoneData data = EntityManager.GetComponentData<MilestoneData>(entity);
                    PrefabBase prefab = prefabSystem.GetPrefab<PrefabBase>(entity);
                    items.Add(new KeyValuePair<int, object>(data.m_Index, new
                    {
                        index = data.m_Index,
                        name = prefab != null ? prefab.name : null,
                        achieved = data.m_Index <= achieved,
                        isCurrent = data.m_Index == achieved + 1,
                        xpRequired = data.m_XpRequried,
                        reward = data.m_Reward,
                        mapTiles = data.m_MapTiles,
                        loanLimit = data.m_LoanLimit,
                        devTreePoints = data.m_DevTreePoints,
                        major = data.m_Major,
                        isVictory = data.m_IsVictory,
                    }));
                }
            }
            var sorted = items.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
            return BridgeResponse.Json(new
            {
                achievedMilestone = achieved,
                xp,
                milestones = sorted,
                note = "isCurrent marks the next unlock; mapTiles is the tile permit reward",
            });
        }

        private BridgeResponse GetFinanceDetail(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            CityServiceBudgetSystem budget = World.GetOrCreateSystemManaged<CityServiceBudgetSystem>();
            CityStatisticsSystem stats = World.GetOrCreateSystemManaged<CityStatisticsSystem>();
            var income = new Dictionary<string, int>();
            var expenses = new Dictionary<string, int>();

            NativeArray<int> incomeArray = budget.GetIncomeArray(out JobHandle incomeDeps);
            incomeDeps.Complete();
            for (int i = 0; i < incomeArray.Length && i < (int)IncomeSource.Count; i++)
            {
                if (incomeArray[i] != 0) income[((IncomeSource)i).ToString()] = incomeArray[i];
            }
            NativeArray<int> expenseArray = budget.GetExpenseArray(out JobHandle expenseDeps);
            expenseDeps.Complete();
            for (int i = 0; i < expenseArray.Length && i < (int)ExpenseSource.Count; i++)
            {
                if (expenseArray[i] != 0) expenses[((ExpenseSource)i).ToString()] = expenseArray[i];
            }

            return BridgeResponse.Json(new
            {
                totalIncome = budget.GetTotalIncome(),
                totalTaxIncome = budget.GetTotalTaxIncome(),
                totalExpenses = budget.GetTotalExpenses(),
                balance = budget.GetBalance(),
                moneyDelta = budget.GetMoneyDelta(),
                income,
                expenses,
                taxableIncome = new
                {
                    residential = Stat(stats, StatisticType.ResidentialTaxableIncome),
                    commercial = Stat(stats, StatisticType.CommercialTaxableIncome),
                    industrial = Stat(stats, StatisticType.IndustrialTaxableIncome),
                    office = Stat(stats, StatisticType.OfficeTaxableIncome),
                },
                wealth = new
                {
                    households = Stat(stats, StatisticType.HouseholdWealth),
                    services = Stat(stats, StatisticType.ServiceWealth),
                    processing = Stat(stats, StatisticType.ProcessingWealth),
                    offices = Stat(stats, StatisticType.OfficeWealth),
                },
                serviceWorkers = new
                {
                    cityServiceWorkers = Stat(stats, StatisticType.CityServiceWorkers),
                    cityServiceMaxWorkers = Stat(stats, StatisticType.CityServiceMaxWorkers),
                    serviceWorkers = Stat(stats, StatisticType.ServiceWorkers),
                    serviceMaxWorkers = Stat(stats, StatisticType.ServiceMaxWorkers),
                },
                note = "income/expenses are monthly rates; workers/wealth/taxableIncome are latest statistics",
            });
        }

        private BridgeResponse GetTourism(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            CityStatisticsSystem stats = World.GetOrCreateSystemManaged<CityStatisticsSystem>();
            int attractiveness = request.TryGetInt("attractiveness", out int rawAttr) ? rawAttr : 0;
            return BridgeResponse.Json(new
            {
                tourists = Stat(stats, StatisticType.TouristCount),
                touristIncome = Stat(stats, StatisticType.TouristIncome),
                lodgingUsed = Stat(stats, StatisticType.LodgingUsed),
                lodgingTotal = Stat(stats, StatisticType.LodgingTotal),
                targetTourists = attractiveness > 0 ? TourismSystem.GetTargetTourists(attractiveness) : (int?)null,
                rawTouristProbability = attractiveness > 0 ? TourismSystem.GetRawTouristProbability(attractiveness) : (float?)null,
                note = "pass ?attractiveness=<int> to estimate target tourists and spawn probability",
            });
        }

        // ---------------------------------------------------------------------
        // P2: tile planning, site recommendation, transit audit, snapshot,
        // utility planning and terrain editing
        // ---------------------------------------------------------------------

        private BridgeResponse GetTilesPlan(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            int top = request.TryGetInt("top", out int rawTop) ? math.clamp(rawTop, 1, 30) : 10;
            var tileReq = new BridgeRequest
            {
                Method = "GET",
                Path = "/city/tiles/list",
                Host = request.Host,
                Origin = request.Origin,
                Token = request.Token,
            };
            tileReq.Query["owned"] = "unowned";
            tileReq.Query["features"] = "true";
            tileReq.Query["limit"] = "1000";
            JObject data = ParseJson(ListMapTiles(tileReq));
            if (data == null || !(data["tiles"] is JArray tiles))
            {
                return BridgeResponse.Error(500, "could not read map tile list");
            }
            var ownedReq = new BridgeRequest { Method = "GET", Path = "/city/tiles/list", Host = request.Host, Origin = request.Origin, Token = request.Token };
            ownedReq.Query["owned"] = "owned";
            ownedReq.Query["limit"] = "1000";
            JObject ownedData = ParseJson(ListMapTiles(ownedReq));
            var ownedCenters = new List<float2>();
            if (ownedData != null && ownedData["tiles"] is JArray ownedTiles)
            {
                foreach (JToken t in ownedTiles)
                {
                    ownedCenters.Add(new float2(t["center"]["x"].Value<float>(), t["center"]["z"].Value<float>()));
                }
            }
            float2 origin = ownedCenters.Count > 0
                ? ownedCenters.Aggregate(float2.zero, (acc, p) => acc + p) / ownedCenters.Count
                : float2.zero;

            var scored = new List<KeyValuePair<double, object>>();
            foreach (JToken t in tiles)
            {
                float2 c = new float2(t["center"]["x"].Value<float>(), t["center"]["z"].Value<float>());
                JObject features = t["features"] as JObject;
                double buildable = features != null && features["BuildableLand"] != null ? features["BuildableLand"].Value<double>() : 0;
                double fertile = features != null && features["FertileLand"] != null ? features["FertileLand"].Value<double>() : 0;
                double forest = features != null && features["Forest"] != null ? features["Forest"].Value<double>() : 0;
                double water = features != null && features["GroundWater"] != null ? features["GroundWater"].Value<double>() : 0;
                double fish = features != null && features["Fish"] != null ? features["Fish"].Value<double>() : 0;
                double ore = features != null && features["Ore"] != null ? features["Ore"].Value<double>() : 0;
                double oil = features != null && features["Oil"] != null ? features["Oil"].Value<double>() : 0;
                double distToCity = math.distance(c, origin);
                double distToOwned = ownedCenters.Count > 0 ? ownedCenters.Min(p => math.distance(c, p)) : distToCity;
                double adjacency = distToOwned < 700 ? 200 : distToOwned < 1400 ? 60 : 0;
                double score = buildable / 4000.0 + adjacency
                    + fertile / 30000.0 + forest / 400000.0 + water / 80000.0
                    + fish / 80000.0 + ore / 200000.0 + oil / 200000.0
                    - distToOwned / 100.0;
                scored.Add(new KeyValuePair<double, object>(score, new
                {
                    index = t["entity"]["index"].Value<int>(),
                    version = t["entity"]["version"].Value<int>(),
                    center = new { x = c.x, z = c.y },
                    distanceToOwned = Math.Round(distToOwned, 1),
                    score = Math.Round(score, 2),
                    buildableLand = Math.Round(buildable),
                    fertileLand = Math.Round(fertile),
                    forest = Math.Round(forest),
                    groundWater = Math.Round(water),
                    fish = Math.Round(fish),
                    ore = Math.Round(ore),
                    oil = Math.Round(oil),
                }));
            }
            var best = scored.OrderByDescending(kv => kv.Key).Take(top).Select(kv => kv.Value).ToList();
            return BridgeResponse.Json(new
            {
                ownedTileCount = ownedCenters.Count,
                recommended = best,
                note = "score combines buildable land, adjacency to owned tiles, natural resources and distance; " +
                       "buy with cs2_buy_map_tiles using the entity index:version",
            });
        }

        private BridgeResponse RecommendSite(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            string kind = request.Query.TryGetValue("kind", out string rawKind)
                ? rawKind.ToLowerInvariant() : "residential";
            float cx = request.TryGetFloat("x", out float rx) ? rx : 0f;
            float cz = request.TryGetFloat("z", out float rz) ? rz : 0f;
            float radius = request.TryGetFloat("radius", out float r) ? math.clamp(r, 100f, 4000f) : 1200f;
            int top = request.TryGetInt("top", out int rt) ? math.clamp(rt, 1, 30) : 8;

            var layers = new Dictionary<string, float[]>();
            int size = 0;
            float cellSize = 224f;
            float worldMin = -7168f;
            foreach (string layer in new[] { "landValue", "groundPollution", "airPollution", "noisePollution", "groundWater" })
            {
                var sub = new BridgeRequest { Method = "GET", Path = "/city/gridmap", Host = request.Host, Origin = request.Origin, Token = request.Token };
                sub.Query["layer"] = layer;
                JObject j = ParseJson(GetGridMap(sub));
                if (j == null || !(j["values"] is JArray arr)) continue;
                float[] vals = new float[arr.Count];
                for (int i = 0; i < arr.Count; i++) vals[i] = arr[i].Value<float>();
                layers[layer] = vals;
                if (j["textureSize"] != null) size = j["textureSize"].Value<int>();
                else if (j["resolution"] != null) size = j["resolution"].Value<int>();
                if (j["cellSize"] != null) cellSize = j["cellSize"].Value<float>();
                if (j["worldMin"] != null) worldMin = j["worldMin"].Value<float>();
            }
            JObject terrain = ParseJson(GetTerrain(request));
            float[] heights = null;
            float[] depths = null;
            int tSize = 0;
            float tCell = 224f;
            float tMin = -7168f;
            if (terrain != null && terrain["heights"] is JArray hArr && terrain["waterDepths"] is JArray wArr)
            {
                heights = new float[hArr.Count];
                depths = new float[wArr.Count];
                for (int i = 0; i < hArr.Count; i++) heights[i] = hArr[i].Value<float>();
                for (int i = 0; i < wArr.Count; i++) depths[i] = wArr[i].Value<float>();
                tSize = terrain["resolution"].Value<int>();
                tCell = terrain["cellSize"].Value<float>();
                tMin = terrain["worldMin"].Value<float>();
            }

            Func<string, float, float, float> sampleLayer = (layer, wx, wz) =>
            {
                if (!layers.TryGetValue(layer, out float[] vals) || size <= 0) return 0f;
                int col = (int)math.floor((wx - worldMin) / cellSize);
                int row = (int)math.floor((wz - worldMin) / cellSize);
                if (col < 0 || row < 0 || col >= size || row >= size) return 0f;
                int idx = row * size + col;
                return idx < vals.Length ? vals[idx] : 0f;
            };
            Func<float, float, float> sampleHeight = (wx, wz) =>
            {
                if (heights == null || tSize <= 0) return 0f;
                int col = (int)math.floor((wx - tMin) / tCell);
                int row = (int)math.floor((wz - tMin) / tCell);
                if (col < 0 || row < 0 || col >= tSize || row >= tSize) return 0f;
                int idx = row * tSize + col;
                return idx < heights.Length ? heights[idx] : 0f;
            };
            Func<float, float, bool> isWater = (wx, wz) =>
            {
                if (depths == null || tSize <= 0) return false;
                int col = (int)math.floor((wx - tMin) / tCell);
                int row = (int)math.floor((wz - tMin) / tCell);
                if (col < 0 || row < 0 || col >= tSize || row >= tSize) return false;
                int idx = row * tSize + col;
                return idx < depths.Length && depths[idx] > 0f;
            };

            float lvWeight = kind == "commercial" || kind == "office" ? 0.06f : kind == "industrial" ? 0.01f : 0.03f;
            float pollWeight = kind == "residential" || kind == "park" ? -0.08f : -0.02f;
            float noiseWeight = kind == "residential" || kind == "park" ? -0.10f : -0.01f;
            float gwWeight = kind == "utility" || kind == "industry" ? 0.05f : 0.01f;

            var candidates = new List<KeyValuePair<double, object>>();
            float step = math.max(56f, cellSize);
            for (float wx = cx - radius; wx <= cx + radius; wx += step)
            {
                for (float wz = cz - radius; wz <= cz + radius; wz += step)
                {
                    if (isWater(wx, wz)) continue;
                    float h = sampleHeight(wx, wz);
                    float slope = math.abs(sampleHeight(wx + step, wz) - h)
                                + math.abs(sampleHeight(wx, wz + step) - h);
                    if (slope > 20f) continue;
                    float lv = sampleLayer("landValue", wx, wz);
                    float gp = sampleLayer("groundPollution", wx, wz);
                    float ap = sampleLayer("airPollution", wx, wz);
                    float np = sampleLayer("noisePollution", wx, wz);
                    float gw = sampleLayer("groundWater", wx, wz);
                    double score = lv * lvWeight + (gp + ap) * pollWeight + np * noiseWeight + gw * gwWeight
                        - math.distance(new float2(wx, wz), new float2(cx, cz)) / 200.0;
                    candidates.Add(new KeyValuePair<double, object>(score, new
                    {
                        x = Math.Round(wx, 1),
                        z = Math.Round(wz, 1),
                        height = Math.Round(h, 1),
                        score = Math.Round(score, 2),
                        landValue = Math.Round(lv, 1),
                        groundPollution = Math.Round(gp, 1),
                        airPollution = Math.Round(ap, 1),
                        noisePollution = Math.Round(np, 1),
                        groundWater = Math.Round(gw, 1),
                    }));
                }
            }
            var best = candidates.OrderByDescending(kv => kv.Key).Take(top).Select(kv => kv.Value).ToList();
            return BridgeResponse.Json(new
            {
                kind,
                center = new { x = cx, z = cz },
                radius,
                candidatesEvaluated = candidates.Count,
                recommended = best,
                note = "score is a weighted heuristic over land value, pollution, noise, groundwater, slope and distance; verify with dryRun before building",
            });
        }

        private BridgeResponse AuditTransit(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            CityStatisticsSystem stats = World.GetOrCreateSystemManaged<CityStatisticsSystem>();
            JObject linesData = ParseJson(ListTransitLines(request));
            JObject trafficData = ParseJson(CityTraffic(request));
            long totalPassengers = 0;
            long totalCargo = 0;
            int usageRecords = 0;
            try
            {
                TransportUsageTrackSystem usage = World.GetOrCreateSystemManaged<TransportUsageTrackSystem>();
                NativeHashMap<int, TransportUsageData> map = usage.GetFilteredTransportUsageData(out JobHandle deps);
                deps.Complete();
                foreach (Unity.Collections.KVPair<int, TransportUsageData> kv in map)
                {
                    totalPassengers += kv.Value.GetTotalPassenger();
                    totalCargo += kv.Value.GetTotalCargo();
                    usageRecords++;
                }
            }
            catch { }

            var passengers = new Dictionary<string, long>
            {
                ["Bus"] = Stat(stats, StatisticType.PassengerCountBus),
                ["Tram"] = Stat(stats, StatisticType.PassengerCountTram),
                ["Subway"] = Stat(stats, StatisticType.PassengerCountSubway),
                ["Train"] = Stat(stats, StatisticType.PassengerCountTrain),
                ["Taxi"] = Stat(stats, StatisticType.PassengerCountTaxi),
                ["Ferry"] = Stat(stats, StatisticType.PassengerCountFerry),
                ["Airplane"] = Stat(stats, StatisticType.PassengerCountAirplane),
                ["Ship"] = Stat(stats, StatisticType.PassengerCountShip),
            };
            return BridgeResponse.Json(new
            {
                lines = linesData != null && linesData["lines"] is JArray la ? la.Count : 0,
                trafficFlowPercent = trafficData != null && trafficData["cityTrafficFlowPercent"] != null
                    ? trafficData["cityTrafficFlowPercent"].Value<double>() : (double?)null,
                bottlenecks = trafficData != null && trafficData["bottlenecks"] != null
                    ? trafficData["bottlenecks"]["count"] : null,
                usageRecords,
                totalPassengers,
                totalCargo,
                passengersByMode = passengers,
                cargo = new
                {
                    truck = Stat(stats, StatisticType.CargoCountTruck),
                    train = Stat(stats, StatisticType.CargoCountTrain),
                    ship = Stat(stats, StatisticType.CargoCountShip),
                    airplane = Stat(stats, StatisticType.CargoCountAirplane),
                },
                note = "combines line panel data, transport usage tracking and the game's traffic flow statistics",
            });
        }

        private BridgeResponse GetCitySnapshot(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            var empty = new BridgeRequest { Method = "GET", Path = "/snapshot", Host = request.Host, Origin = request.Origin, Token = request.Token };
            var sections = new Dictionary<string, object>();
            var calls = new (string key, Func<BridgeRequest, BridgeResponse> fn)[]
            {
                ("overview", r => GetCityOverview()),
                ("demand", r => GetDemand()),
                ("budget", r => GetBudget()),
                ("services", r => GetServices()),
                ("labor", r => GetLabor()),
                ("zoning", r => GetZoning(r)),
                ("notifications", r => GetNotifications(r)),
                ("traffic", r => CityTraffic(r)),
                ("tiles", r => GetTilesInfo()),
                ("districts", r => GetDistricts()),
                ("transitLines", r => ListTransitLines(r)),
                ("milestones", r => GetMilestones(r)),
                ("safety", r => GetSafety(r)),
                ("tourism", r => GetTourism(r)),
                ("financeDetail", r => GetFinanceDetail(r)),
            };
            foreach ((string key, Func<BridgeRequest, BridgeResponse> fn) in calls)
            {
                try
                {
                    JObject parsed = ParseJson(fn(empty));
                    sections[key] = parsed != null ? (object)parsed : new { unavailable = true };
                }
                catch (Exception ex)
                {
                    sections[key] = new { error = ex.Message };
                }
            }
            return BridgeResponse.Json(new
            {
                cityName = World.GetOrCreateSystemManaged<CityConfigurationSystem>().cityName,
                gameDateTime = SafeGameDateTime(World.GetOrCreateSystemManaged<TimeSystem>()),
                sections,
                note = "one-call snapshot of all key city diagnostics for handoff or before/after comparison",
            });
        }

        private BridgeResponse PlanUtilities(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            JObject notifications = ParseJson(GetNotifications(request));
            var utilityWarnings = new List<object>();
            if (notifications != null && notifications["notifications"] is JArray arr)
            {
                foreach (JToken n in arr)
                {
                    string type = n["type"] != null ? n["type"].ToString() : "";
                    if (type.IndexOf("Powerline", StringComparison.OrdinalIgnoreCase) >= 0
                        || type.IndexOf("Pipeline", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        utilityWarnings.Add(new
                        {
                            type,
                            location = n["location"],
                            target = n["target"],
                        });
                    }
                }
            }
            float x1 = 0f, z1 = 0f, x2 = 0f, z2 = 0f;
            bool hasEnds = request.TryGetFloat("x1", out x1)
                & request.TryGetFloat("z1", out z1)
                & request.TryGetFloat("x2", out x2)
                & request.TryGetFloat("z2", out z2);
            object connection = null;
            if (hasEnds)
            {
                var connectReq = new BridgeRequest
                {
                    Method = request.Method,
                    Path = "/build/road/connect",
                    Host = request.Host,
                    Origin = request.Origin,
                    Token = request.Token,
                    Body = request.Body,
                };
                foreach (KeyValuePair<string, string> kv in request.Query) connectReq.Query[kv.Key] = kv.Value;
                if (!connectReq.Query.ContainsKey("prefab")) connectReq.Query["prefab"] = "Small Water Marker";
                connectReq.Query["x1"] = x1.ToString(System.Globalization.CultureInfo.InvariantCulture);
                connectReq.Query["z1"] = z1.ToString(System.Globalization.CultureInfo.InvariantCulture);
                connectReq.Query["x2"] = x2.ToString(System.Globalization.CultureInfo.InvariantCulture);
                connectReq.Query["z2"] = z2.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!connectReq.Query.ContainsKey("dryRun")) connectReq.Query["dryRun"] = "true";
                BridgeResponse result = ConnectRoad(connectReq);
                JObject parsed = ParseJson(result);
                connection = parsed != null ? (object)parsed : new { status = result.Status };
            }
            return BridgeResponse.Json(new
            {
                utilityWarnings,
                warningCount = utilityWarnings.Count,
                connection,
                note = "pass x1/z1/x2/z2 and prefab to preview or apply a utility line (dryRun=true by default)",
            });
        }

        private BridgeResponse EditTerrain(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (!request.TryGetFloat("x", out float x) || !request.TryGetFloat("z", out float z))
            {
                return BridgeResponse.Error(400, "provide ?x=&z= for the brush center");
            }
            string typeName = request.Query.TryGetValue("type", out string rawType) ? rawType : "Shift";
            if (!Enum.TryParse<TerraformingType>(typeName, true, out TerraformingType type)
                || type == TerraformingType.Count)
            {
                return BridgeResponse.Error(400, "type must be Shift, Level, Soften or Slope");
            }
            float radius = request.TryGetFloat("radius", out float rawRadius) ? math.clamp(rawRadius, 8f, 200f) : 40f;
            float strength = request.TryGetFloat("strength", out float rawStrength) ? math.clamp(rawStrength, -1f, 1f) : 0.25f;
            bool dryRun = !request.TryGetBool("dryRun", out bool rawDry) || rawDry;

            TerrainSystem terrainSystem = World.GetOrCreateSystemManaged<TerrainSystem>();
            TerrainHeightData heightData = terrainSystem.GetHeightData(true);
            float3 center = new float3(x, 0f, z);
            float centerHeight = TerrainUtils.SampleHeight(ref heightData, center);
            float northHeight = TerrainUtils.SampleHeight(ref heightData, new float3(x, 0f, z + radius));
            float eastHeight = TerrainUtils.SampleHeight(ref heightData, new float3(x + radius, 0f, z));
            float slopeDegrees = math.degrees(math.atan2(
                math.sqrt((northHeight - centerHeight) * (northHeight - centerHeight)
                        + (eastHeight - centerHeight) * (eastHeight - centerHeight)), radius));

            if (dryRun)
            {
                return BridgeResponse.Json(new
                {
                    dryRun = true,
                    type = type.ToString(),
                    center = new { x, z },
                    radius,
                    strength,
                    centerHeight,
                    slopeDegrees = Math.Round(slopeDegrees, 2),
                    note = "preview only; pass dryRun=false to apply through TerrainSystem.ApplyBrush (save first)",
                });
            }

            try
            {
                Texture2D brushTexture = new Texture2D(16, 16, TextureFormat.RGBA32, false);
                Color[] pixels = new Color[256];
                for (int py = 0; py < 16; py++)
                {
                    for (int px = 0; px < 16; px++)
                    {
                        float dx = (px + 0.5f) / 16f * 2f - 1f;
                        float dy = (py + 0.5f) / 16f * 2f - 1f;
                        float falloff = math.saturate(1f - math.sqrt(dx * dx + dy * dy));
                        pixels[py * 16 + px] = new Color(falloff, falloff, falloff, falloff);
                    }
                }
                brushTexture.SetPixels(pixels);
                brushTexture.Apply();

                Brush brush = default;
                brush.m_Position = new float3(x, centerHeight, z);
                brush.m_Target = brush.m_Position;
                brush.m_Start = brush.m_Position;
                brush.m_Size = radius * 2f;
                brush.m_Strength = strength;
                brush.m_Opacity = 1f;
                brush.m_Angle = 0f;
                Bounds2 area = new Bounds2(new float2(x - radius, z - radius), new float2(x + radius, z + radius));

                terrainSystem.ApplyBrush(type, area, brush, brushTexture);
                terrainSystem.TriggerAsyncChange();
                UnityEngine.Object.Destroy(brushTexture);
                return BridgeResponse.Json(new
                {
                    applied = true,
                    type = type.ToString(),
                    center = new { x, z },
                    radius,
                    strength,
                    note = "terrain brush applied through the game's native terrain system",
                });
            }
            catch (Exception ex)
            {
                return BridgeResponse.Error(500, $"terrain brush failed: {ex.Message}");
            }
        }
    }
}
