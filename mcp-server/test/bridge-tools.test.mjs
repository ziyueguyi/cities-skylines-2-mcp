import test from "node:test";
import assert from "node:assert/strict";
import http from "node:http";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

async function openBridge(t, env = {}) {
  const requests = [];
  const server = http.createServer((request, response) => {
    requests.push({ method: request.method, url: new URL(request.url, "http://localhost") });
    if (request.url === "/ping" && env.TEST_REDIRECT) {
      response.writeHead(302, {Location:"/state"});
      response.end();
      return;
    }
    response.writeHead(200, { "Content-Type": "application/json" });
    if (request.url.startsWith("/build/road/connect?") && request.url.includes("prefab=SnapTest")) {
      const z = request.url.includes("z1=51") ? 51 : 99;
      response.end(JSON.stringify({dryRun:true, controlPoints:[20,40,60,80].map(x => ({x,z}))}));
      return;
    }
    if (request.url.startsWith("/prefabs/info?name=SnapTest")) {
      response.end(JSON.stringify({network:{width:16}}));
      return;
    }
    if (request.url.startsWith("/entity/inspect?")) {
      response.end(JSON.stringify({ entity: {index: 42, version: 3}, flags: ["building"],
        prefab: "House", position: {x: 50, z: 50} }));
      return;
    }
    if (request.url.startsWith("/prefabs/info?name=House")) {
      response.end(JSON.stringify({ building: {lotMeters:{width:16,depth:16}},
        geometry:{boundsMin:{x:-8,z:-8},boundsMax:{x:8,z:8}} }));
      return;
    }
    response.end(JSON.stringify({ zoned: true }));
  });
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  t.after(() => new Promise((resolve) => server.close(resolve)));
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [fileURLToPath(new URL("../dist/index.js", import.meta.url))],
    env: { ...process.env, ...env, CS2_BRIDGE_URL: `http://127.0.0.1:${server.address().port}` },
    stderr: "pipe",
  });
  const client = new Client({ name: "regression-tests", version: "1.0.0" });
  t.after(() => client.close());
  await client.connect(transport);
  return { client, requests };
}

test("game bridge requests refuse redirects", async (t) => {
  const {client,requests} = await openBridge(t,{TEST_REDIRECT:"1"});
  assert.equal((await client.callTool({name:"cs2_ping",arguments:{}})).isError,true);
  assert.deepEqual(requests.map(r => r.url.pathname),["/ping"]);
});

test("malformed standalone selection cannot disable the boundary", async (t) => {
  const {client,requests} = await openBridge(t, {CS2_SELECTION:JSON.stringify({polygon:[]})});
  const response = await client.callTool({name:"cs2_zone_area",arguments:{
    zone:"Residential Low",x:0,z:0,radius:32
  }});
  assert.equal(response.isError,true);
  assert.match(response.content[0].text,/Invalid selection configuration/);
  assert.equal(requests.length,0);
});

test("readonly blocks mutations before HTTP but permits reads and explicit previews", async (t) => {
  const {client,requests} = await openBridge(t, {CS2_MODE:"readonly"});
  const call = (name, args = {}) => client.callTool({name,arguments:args});
  for (const [name,args] of [
    ["cs2_save_game",{}], ["cs2_demolish",{index:42,version:3}],
    ["cs2_terrain_edit",{x:0,z:0,dryRun:false}],
    ["cs2_place_transit_stop",{type:"bus",x:10,z:20}],
    ["cs2_zone_area",{zone:"None",x:0,z:0,radius:32}]
  ]) {
    const response = await call(name,args);
    assert.equal(response.isError,true);
    assert.match(response.content[0].text,/Read-only mode/);
  }
  assert.equal(requests.length,0);
  assert.ok(!(await call("cs2_ping")).isError);
  assert.ok(!(await call("cs2_terrain_edit",{x:0,z:0,dryRun:true})).isError);
  assert.deepEqual(requests.map(r => r.method),["GET","POST"]);
  assert.equal(requests[1].url.searchParams.get("dryRun"),"true");
  const grid = {x0:0,z0:0,x1:80,z1:80,dx:40,dz:40,minor:"Two-Lane Road"};
  assert.equal((await call("cs2_build_grid",grid)).isError,true);
  assert.equal(requests.length,2);
  assert.ok(!(await call("cs2_build_grid",{...grid,dryRun:true})).isError);
  assert.equal(requests[2].url.pathname,"/build/grid");
  assert.equal(requests[2].url.searchParams.get("dryRun"),"true");
  const utility = {x1:0,z1:0,x2:80,z2:80};
  assert.equal((await call("cs2_utility_plan",{...utility,dryRun:false})).isError,true);
  assert.equal(requests.length,3);
  assert.ok(!(await call("cs2_terrain_edit",{x:0,z:0})).isError);
  assert.ok(!(await call("cs2_utility_plan",utility)).isError);
  assert.deepEqual(requests.slice(3).map(r => r.url.searchParams.get("dryRun")),["true","true"]);
});

test("concurrent tool logs link each request to its own call", async (t) => {
  const fs = await import("node:fs/promises");
  const { join } = await import("node:path");
  const dir = await fs.mkdtemp(join((await import("node:os")).tmpdir(), "cs2-log-"));
  const { client } = await openBridge(t, {CS2_TOOL_LOG_DIR:dir, CS2_OPERATION_ID:"log-test"});
  await Promise.all(["cs2_ping","cs2_game_state"].map(name => client.callTool({name,arguments:{}})));
  const rows = (await fs.readFile(join(dir,"mcp-tools.jsonl"),"utf8")).trim().split("\n").map(JSON.parse);
  assert.equal(rows.length,4);
  for (const row of rows.filter(r => r.kind === "tool")) {
    const request = rows.find(r => r.kind === "http" && r.callId === row.callId);
    assert.equal(request.tool,row.tool);
    assert.equal(request.route,row.tool === "cs2_ping" ? "/ping" : "/state");
    assert.equal(row.operationId,"log-test");
  }
  assert.equal(new Set(rows.map(r => r.callId)).size,2);
  const invalid = await client.callTool({name:"cs2_plan_roads",arguments:{kind:"invalid"}});
  assert.equal(invalid.isError,true);
  const last = JSON.parse((await fs.readFile(join(dir,"mcp-tools.jsonl"),"utf8")).trim().split("\n").at(-1));
  assert.equal(last.tool,"cs2_plan_roads");
  assert.equal(last.status,"failed");
  assert.equal(last.arguments.kind,"invalid");
});

test("transit requests carry the selection for game-side stop resolution", async (t) => {
  const polygon = [{x:0,z:0},{x:100,z:0},{x:100,z:100},{x:0,z:100}];
  const {client,requests} = await openBridge(t, {CS2_SELECTION:JSON.stringify({stayInside:true,polygon})});
  const stop = await client.callTool({name:"cs2_place_transit_stop",arguments:{type:"bus",x:50,z:50}});
  const line = await client.callTool({name:"cs2_create_transit_line",arguments:{
    type:"bus",stops:[{x:30,z:30},{x:70,z:70}]
  }});
  assert.ok(!stop.isError && !line.isError);
  assert.equal(requests.length,2);
  for (const request of requests)
    assert.deepEqual(JSON.parse(request.url.searchParams.get("stayInsidePolygon")),polygon);
});

test("snapped road outside selection only sends preview and prefab lookup", async (t) => {
  const selection = {stayInside:true, polygon:[{x:0,z:0},{x:100,z:0},{x:100,z:100},{x:0,z:100}]};
  const {client,requests} = await openBridge(t, {CS2_SELECTION:JSON.stringify(selection),CS2_ROAD_MARGIN:"8"});
  const result = await client.callTool({name:"cs2_connect_road",arguments:{
    prefab:"SnapTest",x1:20,z1:50,x2:80,z2:50,snap:4
  }});
  assert.equal(result.isError,true);
  assert.equal(requests.length,2);
  assert.equal(requests[0].url.searchParams.get("dryRun"),"true");
  assert.equal(requests[1].method,"GET");
  const inside = await client.callTool({name:"cs2_connect_road",arguments:{
    prefab:"SnapTest",x1:20,z1:51,x2:80,z2:51,snap:4
  }});
  assert.ok(!inside.isError);
  assert.equal(requests.length,5);
  assert.deepEqual(JSON.parse(requests[4].url.searchParams.get("stayInsidePolygon")), selection.polygon);
});

test("selected demolition validates entity version and footprint before POST", async (t) => {
  const selection = {stayInside:true, entities:["42:3","42:4"],
    polygon:[{x:0,z:0},{x:100,z:0},{x:100,z:100},{x:0,z:100}]};
  const {client, requests} = await openBridge(t, {CS2_SELECTION:JSON.stringify(selection)});
  const remove = version => client.callTool({name:"cs2_demolish", arguments:{index:42,version}});
  assert.equal((await remove(2)).isError, true);
  assert.equal(requests.length, 0);
  assert.equal((await remove(4)).isError, true);
  assert.equal(requests.length, 1);
  assert.ok(!(await remove(3)).isError);
  assert.deepEqual(requests.map(r => r.method), ["GET","GET","GET","POST"]);
});

test("offline planning flags road corridors that cross the active selection", async (t) => {
  const polygon = [{x:0,z:0},{x:100,z:0},{x:100,z:100},{x:0,z:100}];
  const {client,requests} = await openBridge(t, {
    CS2_SELECTION:JSON.stringify({stayInside:true,polygon}), CS2_ROAD_MARGIN:"8"
  });
  const response = await client.callTool({name:"cs2_plan_roads",arguments:{
    kind:"grid",x:20,z:20,spacing:40,count:2
  }});
  const plan = JSON.parse(response.content[0].text);
  assert.deepEqual(plan.outsideSelection,[2,3,6,7,8,9,10,11]);
  assert.equal(requests.length,0);
});

test("road previews flag steep ramps and overlapping elevations", async (t) => {
  const {client,requests} = await openBridge(t);
  const plan = async (kind,rise) => {
    const result = await client.callTool({name:"cs2_plan_roads", arguments:{kind,x:0,z:0,radius:20,rise}});
    return JSON.parse(result.content[0].text);
  };
  const ramp = await plan("ramp",20);
  assert.ok(ramp.maxGradePercent > 10);
  assert.ok(ramp.warnings.some(w => w.includes("grade")));
  assert.ok(ramp.warnings.some(w => w.includes("shorter")));
  const diamond = await plan("diamond",0);
  assert.equal(diamond.clearance,0);
  assert.ok(diamond.warnings.some(w => w.includes("separation")));
  assert.equal(requests.length,0);
});

test("offline roads connect grid intersections, close rings and preserve elevation", async (t) => {
  const { client, requests } = await openBridge(t);
  const plan = async kind => {
    const result = await client.callTool({ name: "cs2_plan_roads", arguments: {
      kind, x: 100, z: 200, count: 2, radius: 60, rise: 8
    } });
    assert.ok(!result.isError, JSON.stringify(result));
    const data = JSON.parse(result.content[0].text);
    assert.equal(data.previewOnly, true);
    return data.segments;
  };
  const grid = await plan("grid");
  assert.equal(grid.length, 12);
  assert.equal(grid.flat().filter(p => p.x === 200 && p.z === 300).length, 4);
  for (const kind of ["roundabout", "ramp", "spiral"]) {
    const segments = await plan(kind);
    for (let i = 1; i < segments.length; i++)
      assert.deepEqual(segments[i - 1][1], segments[i][0]);
    const end = segments.at(-1)[1];
    if (kind === "roundabout") assert.deepEqual(end, segments[0][0]);
    else assert.equal(end.elevation, 8);
  }
  const diamond = await plan("diamond");
  assert.equal(diamond.length, 16);
  assert.deepEqual(new Set(diamond.flat().filter(p => p.x === 100 && p.z === 200)
    .map(p => p.elevation)), new Set([0, 8]));
  assert.equal(requests.length, 0);
});

test("approved construction checks that the operation is still active before POST", async (t) => {
  const fs = await import("node:fs/promises");
  const { join } = await import("node:path");
  const dir = await fs.mkdtemp(join((await import("node:os")).tmpdir(), "cs2-active-"));
  let active = false;
  const approvals = [];
  const control = http.createServer(async (req, res) => {
    let body = "";
    for await (const chunk of req) body += chunk;
    const data = JSON.parse(body);
    if (req.url === "/approval") {
      const base = join(dir, data.id);
      approvals.push(JSON.parse(await fs.readFile(base + ".pending","utf8")).path);
      await fs.rename(base + ".pending", base + ".approved");
      res.end(JSON.stringify({accepted:true}));
      return;
    }
    assert.equal(req.url, "/operations/active");
    assert.equal(data.operationId, "active-test");
    res.writeHead(active ? 200 : 409);
    res.end(JSON.stringify({active}));
  });
  await new Promise(resolve => control.listen(0, "127.0.0.1", resolve));
  t.after(() => control.close());
  const {client,requests} = await openBridge(t, {
    CS2_TOOL_LOG_DIR:dir, CS2_OPERATION_ID:"active-test", CS2_MODE:"construction",
    CS2_AGENT_SESSION:"session", CS2_AGENT_PORT:String(control.address().port)
  });
  const build = () => client.callTool({name:"cs2_zone_area", arguments:{
    zone:"Residential Low",x:0,z:0,radius:32
  }});
  const stopped = await build();
  assert.equal(stopped.isError,true);
  assert.match(stopped.content[0].text,/stopped or superseded/);
  assert.equal(requests.length,0);
  active = true;
  assert.ok(!(await build()).isError);
  assert.equal(requests.length,1);
  assert.equal(requests[0].method,"POST");
  const tax = await client.callTool({name:"cs2_set_tax",arguments:{area:"Residential",rate:10}});
  assert.ok(!tax.isError);
  assert.equal(approvals.length,3);
  assert.equal(approvals[2],"/city/taxes/set?area=Residential&rate=10");
});

test("construction waits for a single approval before sending the request", async (t) => {
  const fs = await import("node:fs/promises");
  const { join } = await import("node:path");
  const dir = await fs.mkdtemp(join((await import("node:os")).tmpdir(), "cs2-approval-"));
  let checkpoints = 0;
  const checkpoint = http.createServer((req, res) => {
    if (req.url === "/approval") {
      res.end(JSON.stringify({accepted:true}));
      return;
    }
    assert.equal(req.url, "/operations/checkpoint");
    checkpoints++;
    res.writeHead(503);
    res.end(JSON.stringify({error: "Backup limit reached"}));
  });
  await new Promise(resolve => checkpoint.listen(0, "127.0.0.1", resolve));
  t.after(() => checkpoint.close());
  const { client, requests } = await openBridge(t, {
    CS2_TOOL_LOG_DIR: dir, CS2_OPERATION_ID: "test", CS2_MODE: "construction",
    CS2_AGENT_SESSION: "test-session", CS2_AGENT_PORT: String(checkpoint.address().port)
  });
  const result = client.callTool({ name: "cs2_terrain_edit", arguments: {
    x: 10, z: 20, radius: 10, dryRun: false
  } });
  let pending;
  for (let i = 0; i < 100 && !pending; i++) {
    await new Promise(resolve => setTimeout(resolve, 50));
    pending = (await fs.readdir(dir)).find(file => file.endsWith(".pending"));
  }
  assert.ok(pending);
  assert.equal(requests.length, 0);
  const ticket = JSON.parse(await fs.readFile(join(dir, pending), "utf8"));
  assert.equal(ticket.operationId, "test");
  assert.match(ticket.path, /terrain\/edit/);
  await fs.rename(join(dir, pending), join(dir, pending.replace(".pending", ".approved")));
  assert.equal((await result).isError, true);
  assert.equal(checkpoints, 1);
  assert.equal(requests.length, 0);
  assert.ok((await fs.readdir(dir)).some(file => file.endsWith(".used")));
});

test("zoning tools validate and forward rectangle, square and overwrite options", async (t) => {
  const { client, requests } = await openBridge(t);
  const rectangle = await client.callTool({ name: "cs2_zone_area", arguments: {
    zone: "Residential Low", x1: 0, z1: 8, x2: 32, z2: 40, overwrite: false,
  } });
  assert.ok(!rectangle.isError, JSON.stringify(rectangle));
  assert.equal(requests[0].method, "POST");
  assert.equal(requests[0].url.searchParams.get("zone"), "Residential Low");
  assert.equal(requests[0].url.searchParams.get("x1"), "0");
  assert.equal(requests[0].url.searchParams.get("z2"), "40");
  assert.equal(requests[0].url.searchParams.get("overwrite"), "false");
  assert.ok(!requests[0].url.searchParams.has("x"));

  const partial = await client.callTool({ name: "cs2_zone_area", arguments: {
    zone: "Residential Low", x: 0, z: 0, x1: 8,
  } });
  assert.equal(partial.isError, true);
  assert.equal(requests.length, 1);

  const missing = await client.callTool({ name: "cs2_zone_area", arguments: { zone: "None" } });
  assert.equal(missing.isError, true);
  assert.equal(requests.length, 1);

  await client.callTool({ name: "cs2_zone_area", arguments: { zone: "None", x: 0, z: 0, radius: 32 } });
  assert.equal(requests[1].url.searchParams.get("radius"), "32");
  assert.equal(requests[1].url.searchParams.get("zone"), "None");
  const tools = await client.listTools();
  const zoning = tools.tools.find((tool) => tool.name === "cs2_zone_area");
  assert.match(zoning.description, /square/);
  assert.ok(!zoning.inputSchema.required.includes("x"));
});

test("PR 4 tools preserve POST mutations, GET diagnostics, encoding and dry runs", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = async (name, args) => {
    const result = await client.callTool({ name, arguments: args });
    assert.ok(!result.isError, JSON.stringify(result));
    return requests.at(-1);
  };
  let request = await call("cs2_resource_tax", { resource: "Minerals", rate: -10 });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("rate"), "-10");
  const count = requests.length;
  const invalid = await client.callTool({ name: "cs2_resource_tax", arguments: { rate: -10 } });
  assert.equal(invalid.isError, true);
  assert.equal(requests.length, count);

  request = await call("cs2_create_route", { type: "airplane", cargo: true,
    stops: [{ index: 1, version: 2 }, { index: 3, version: 4 }], name: "Airport + Cargo" });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("name"), "Airport + Cargo");
  assert.equal(request.url.searchParams.get("stops"), "1:2;3:4");

  request = await call("cs2_connect_road", { prefab: "Small Road", x1: 0, z1: 0, x2: 80, z2: 0, dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("dryRun"), "true");

  request = await call("cs2_build_grid", { x0: 0, z0: 0, x1: 80, z1: 80, dx: 40, dz: 40,
    minor: "Small Road", force: true, dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("dryRun"), "true");
  assert.equal(request.url.searchParams.get("force"), "true");
  assert.equal((await call("cs2_grid_status", {})).method, "GET");
  assert.equal((await call("cs2_tool_status", {})).method, "GET");
  assert.equal((await call("cs2_specialized_area", { list: true })).method, "GET");

  const tools = await client.listTools();
  for (const name of ["cs2_popups", "cs2_wait_simulation", "cs2_zone_area", "cs2_build_grid",
    "cs2_district_detail", "cs2_replace_net", "cs2_specialized_area", "cs2_create_route", "cs2_tool_status"]) {
    assert.ok(tools.tools.some((tool) => tool.name === name), `Missing tool: ${name}`);
  }
});

test("1.7 fence, activity divert and leisure tools forward routes and parameters", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = async (name, args) => {
    const result = await client.callTool({ name, arguments: args });
    assert.ok(!result.isError, JSON.stringify(result));
    return requests.at(-1);
  };

  const names = [
    "cs2_list_fence_prefabs", "cs2_list_fences", "cs2_build_fence",
    "cs2_list_activity_props", "cs2_place_activity_prop",
    "cs2_activity_locations", "cs2_activity_diverts",
    "cs2_leisure_overview", "cs2_leisure_districts", "cs2_leisure_types",
  ];
  const tools = await client.listTools();
  for (const name of names) {
    assert.ok(tools.tools.some((tool) => tool.name === name), `Missing tool: ${name}`);
  }

  let request = await call("cs2_list_fence_prefabs", { query: "Wooden Fence", limit: 20 });
  assert.equal(request.method, "GET");
  assert.equal(request.url.pathname, "/prefabs/fences");
  assert.equal(request.url.searchParams.get("query"), "Wooden Fence");

  request = await call("cs2_build_fence", { road: "12:3", side: "left", gap: 1.5,
    prefab: "Stone Fence", t1: 0.1, t2: 0.9, dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/build/fence");
  assert.equal(request.url.searchParams.get("road"), "12:3");
  assert.equal(request.url.searchParams.get("gap"), "1.5");
  assert.equal(request.url.searchParams.get("t2"), "0.9");
  assert.equal(request.url.searchParams.get("dryRun"), "true");

  request = await call("cs2_place_activity_prop", { prefab: "Park Bench + Activity", x: 10, z: -20, rotation: 90 });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/build/activity-prop");
  assert.equal(request.url.searchParams.get("prefab"), "Park Bench + Activity");
  assert.equal(request.url.searchParams.get("rotation"), "90");

  for (const [name, path] of [
    ["cs2_list_fences", "/city/fences"],
    ["cs2_list_activity_props", "/prefabs/activity-props"],
    ["cs2_activity_locations", "/city/activity/locations"],
    ["cs2_activity_diverts", "/city/activity/diverts"],
    ["cs2_leisure_overview", "/city/leisure"],
    ["cs2_leisure_districts", "/city/leisure/districts"],
    ["cs2_leisure_types", "/city/leisure/types"],
  ]) {
    assert.equal((await call(name, {})).url.pathname, path);
    assert.equal(requests.at(-1).method, "GET");
  }
});

test("advanced diagnostic and planning tools route and encode correctly", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = async (name, args) => {
    const result = await client.callTool({ name, arguments: args });
    assert.ok(!result.isError, JSON.stringify(result));
    return requests.at(-1);
  };
  const tools = await client.listTools();
  for (const name of [
    "cs2_fence_diagnostics", "cs2_power_link", "cs2_service_coverage", "cs2_safety",
    "cs2_milestones", "cs2_finance_detail", "cs2_tourism", "cs2_tiles_plan",
    "cs2_site_recommend", "cs2_transit_audit", "cs2_city_snapshot",
    "cs2_utility_plan", "cs2_terrain_edit",
  ]) {
    assert.ok(tools.tools.some((tool) => tool.name === name), `Missing tool: ${name}`);
  }
  let request = await call("cs2_fence_diagnostics", { road: "12:3" });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/build/fence/diagnose");
  assert.equal(request.url.searchParams.get("road"), "12:3");

  request = await call("cs2_power_link", { x1: -896, z1: -23, x2: -837, z2: -38 });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/build/power/link");
  assert.equal(request.url.searchParams.get("x2"), "-837");

  request = await call("cs2_site_recommend", { kind: "residential", x: -400, z: -200, radius: 900, top: 5 });
  assert.equal(request.method, "GET");
  assert.equal(request.url.pathname, "/city/site-recommend");
  assert.equal(request.url.searchParams.get("kind"), "residential");
  assert.equal(request.url.searchParams.get("radius"), "900");

  request = await call("cs2_terrain_edit", { x: 100, z: -200, radius: 40, type: "Level", strength: 0.3, dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/build/terrain/edit");
  assert.equal(request.url.searchParams.get("type"), "Level");
  assert.equal(request.url.searchParams.get("dryRun"), "true");

  request = await call("cs2_utility_plan", { dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/build/utility/plan");

  for (const [name, path] of [
    ["cs2_service_coverage", "/city/service-coverage"],
    ["cs2_safety", "/city/safety"],
    ["cs2_milestones", "/city/milestones"],
    ["cs2_finance_detail", "/city/finance/detail"],
    ["cs2_tourism", "/city/tourism"],
    ["cs2_tiles_plan", "/city/tiles/plan"],
    ["cs2_transit_audit", "/city/transit/audit"],
    ["cs2_city_snapshot", "/city/snapshot"],
  ]) {
    assert.equal((await call(name, {})).url.pathname, path);
    assert.equal(requests.at(-1).method, "GET");
  }
});
