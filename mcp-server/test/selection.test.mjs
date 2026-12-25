import test from "node:test";
import assert from "node:assert/strict";
import { containsCircle, containsZone, containsRoad, containsBuilding, containsSegment } from "../dist/selection.js";

test("picked road checks the entire cubic curve and requires a known width", () => {
  const polygon = [{x:0,z:0},{x:100,z:0},{x:100,z:100},{x:0,z:100}];
  const points = [20,40,60,80].map(x => ({x,z:50}));
  assert.equal(containsSegment(polygon, points, 8), true);
  assert.equal(containsSegment(polygon, points, undefined), false);
  points[1].z = points[2].z = 120;
  assert.equal(containsSegment(polygon, points, 8), false);
});

test("building footprint includes asymmetric geometry and rejects missing dimensions", () => {
  const polygon = [{x:0,z:0},{x:100,z:0},{x:100,z:100},{x:0,z:100}];
  const info = { building:{lotMeters:{width:16,depth:16}},
    geometry:{boundsMin:{x:-8,z:-8},boundsMax:{x:25,z:8}} };
  const check = (x, data) => containsBuilding(polygon, new URLSearchParams({x,z:50}), data);
  assert.equal(check(50,info), true);
  assert.equal(check(30,info), false);
  assert.equal(check(50,{}), false);
});

test("straight roads cannot cross a concave gap or exceed the margin", () => {
  const polygon = [[0,0],[100,0],[100,100],[60,100],[60,40],[40,40],[40,100],[0,100]]
    .map(([x,z]) => ({x,z}));
  const check = query => containsRoad(polygon, new URLSearchParams(query), 8);
  assert.equal(check("x1=20&z1=20&x2=80&z2=20"), true);
  assert.equal(check("x1=20&z1=80&x2=80&z2=80"), false);
  assert.equal(check("x1=20&z1=5&x2=80&z2=5"), false);
  assert.equal(check("x1=20&z1=20&x2=80&z2=20&cx=40&cz=80"), false);
  assert.equal(check("x1=20&z1=20&x2=80&z2=20&cx=50&cz=30"), true);
  assert.equal(check("x1=20&z1=20&x2=80&z2=20&cx=50"), false);
});

test("zoning checks reversed corners, square footprint and incomplete coordinates", () => {
  const polygon = [{x:0,z:0},{x:100,z:0},{x:100,z:100},{x:0,z:100}];
  const check = query => containsZone(polygon, new URLSearchParams(query));
  assert.equal(check("x1=60&z1=60&x2=40&z2=40"), true);
  assert.equal(check("x=50&z=50&radius=20"), true);
  assert.equal(check("x=15&z=50&radius=10"), false);
  assert.equal(check("x1=40&z1=40&x2=60"), false);
});

test("brush must clear the edges of a concave selection", () => {
  const polygon = [[0,0],[100,0],[100,40],[40,40],[40,100],[0,100]]
    .map(([x,z]) => ({x,z}));
  assert.equal(containsCircle(polygon, {x:20,z:60}, 19), true);
  assert.equal(containsCircle(polygon, {x:20,z:60}, 21), false);
  assert.equal(containsCircle(polygon, {x:60,z:60}, 8), false);
  assert.equal(containsCircle(polygon, {x:30,z:30}, 15), false);
  assert.equal(containsCircle(polygon, {x:NaN,z:10}, 8), false);
});
