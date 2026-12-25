type Point = { x: number; z: number };

export function containsSegment(polygon: Point[], points: Point[], width: number) {
  if (!Array.isArray(points) || points.length !== 4 || !Number.isFinite(width) || width <= 0 ||
      points.some(p => !p || !Number.isFinite(p.x) || !Number.isFinite(p.z))) return false;
  const [a,b,c,d] = points;
  const distance = (p: Point, q: Point) => Math.hypot(p.x - q.x, p.z - q.z);
  const speed = 3 * Math.max(distance(a,b), distance(b,c), distance(c,d));
  if (speed <= 0 || speed > 6000) return false;
  const steps = Math.ceil(speed / 8);
  const radius = width / 2 + 8 + speed / (2 * steps);
  for (let i = 0; i <= steps; i++) {
    const t = i / steps, u = 1 - t;
    const coordinate = (key: keyof Point) => u**3 * a[key] + 3*u*u*t*b[key] +
      3*u*t*t*c[key] + t**3*d[key];
    if (!containsCircle(polygon, {x:coordinate("x"), z:coordinate("z")}, radius)) return false;
  }
  return true;
}

export function containsBuilding(polygon: Point[], params: URLSearchParams, info: {
  building?: { lotMeters: { width: number; depth: number } };
  geometry?: { boundsMin: Point; boundsMax: Point };
}) {
  const lot = info.building?.lotMeters;
  const bounds = info.geometry;
  if (!lot || !bounds || !params.has("x") || !params.has("z") ||
      !(lot.width > 0 && lot.depth > 0)) return false;
  const { boundsMin: min, boundsMax: max } = bounds;
  if (!min || !max) return false;
  const halfX = Math.max(lot.width / 2, Math.abs(min.x), Math.abs(max.x));
  const halfZ = Math.max(lot.depth / 2, Math.abs(min.z), Math.abs(max.z));
  return containsCircle(polygon, { x: Number(params.get("x")), z: Number(params.get("z")) },
    Math.hypot(halfX, halfZ) + 8);
}

export function containsRoad(polygon: Point[], params: URLSearchParams, margin = 32) {
  if (!Number.isFinite(margin) || margin < 1) return false;
  const read = (key: string) => params.has(key) ? Number(params.get(key)) : NaN;
  const x = read("x1"), z = read("z1"), dx = read("x2") - x, dz = read("z2") - z;
  const length = Math.hypot(dx, dz);
  if (!(length >= 8 && length <= 1500)) return false;
  const curved = params.has("cx") || params.has("cz");
  const mx = curved ? read("cx") - x : dx / 2;
  const mz = curved ? read("cz") - z : dz / 2;
  // The quadratic derivative is a linear interpolation of the two endpoint derivatives.
  const speed = 2 * Math.max(Math.hypot(mx, mz), Math.hypot(dx - mx, dz - mz));
  if (!Number.isFinite(speed) || speed > 6000) return false;
  const steps = Math.ceil(speed / 8);
  const radius = margin + speed / (2 * steps);
  for (let i = 0; i <= steps; i++) {
    const t = i / steps;
    const factor = 2 * t * (1 - t);
    if (!containsCircle(polygon, {
      x: x + factor * mx + t * t * dx, z: z + factor * mz + t * t * dz
    }, radius))
      return false;
  }
  return true;
}

export function containsZone(polygon: Point[], params: URLSearchParams) {
  const read = (key: string) => params.has(key) ? Number(params.get(key)) : NaN;
  let x = read("x"), z = read("z");
  let halfX = Number(params.get("radius") ?? 200), halfZ = halfX;
  if (["x1", "z1", "x2", "z2"].some(key => params.has(key))) {
    const x1 = read("x1"), x2 = read("x2"), z1 = read("z1"), z2 = read("z2");
    x = (x1 + x2) / 2;
    z = (z1 + z2) / 2;
    halfX = Math.abs(x2 - x1) / 2;
    halfZ = Math.abs(z2 - z1) / 2;
  } else if (halfX < 8 || halfX > 200) return false;
  // Sample the cell-margin-padded rectangle instead of its circumscribed
  // circle: a rectangle hugging a straight selection boundary is safe to
  // paint, while the circle around it is not, which rejected border zones.
  const margin = 8;
  const minX = x - halfX - margin, maxX = x + halfX + margin;
  const minZ = z - halfZ - margin, maxZ = z + halfZ + margin;
  if (![minX, maxX, minZ, maxZ].every(Number.isFinite)) return false;
  const stepsX = Math.max(1, Math.ceil((maxX - minX) / 8));
  const stepsZ = Math.max(1, Math.ceil((maxZ - minZ) / 8));
  for (let i = 0; i <= stepsX; i++) {
    const px = minX + (maxX - minX) * i / stepsX;
    for (let j = 0; j <= stepsZ; j++) {
      const pz = minZ + (maxZ - minZ) * j / stepsZ;
      if (!containsCircle(polygon, { x: px, z: pz }, 0)) return false;
    }
  }
  return true;
}

export function containsCircle(polygon: Point[], center: Point, radius: number) {
  if (!Array.isArray(polygon) || polygon.length < 3 || radius < 0 ||
      ![center.x, center.z, radius].every(Number.isFinite)) return false;
  let inside = false;
  for (let i = 0; i < polygon.length; i++) {
    const a = polygon[i], b = polygon[(i + 1) % polygon.length];
    if (!a || !b || ![a.x, a.z, b.x, b.z].every(Number.isFinite)) return false;
    const dx = b.x - a.x, dz = b.z - a.z;
    const lengthSquared = dx * dx + dz * dz;
    if (!lengthSquared) continue;
    const t = Math.max(0, Math.min(1,
      ((center.x - a.x) * dx + (center.z - a.z) * dz) / lengthSquared));
    if (Math.hypot(center.x - a.x - t * dx, center.z - a.z - t * dz) < radius) return false;
    if ((a.z > center.z) !== (b.z > center.z) &&
        center.x < a.x + dx * (center.z - a.z) / dz) inside = !inside;
  }
  return inside;
}
