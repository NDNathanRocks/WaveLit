'use strict';

// Overlays: subtle particle and light layers over any wallpaper, most of them responding to the cursor.
// Every particle is stateless: its home is a hash of its grid cell and its motion a function of the shared
// timeline, so every Extend slice draws the same particle in the same place with no syncing.
// The cursor (pointer.js: spring-smoothed, with a trail) acts in two ways:
//  - "holes" (Stardust, Constellation): each recent cursor position opens a hole that grows in and closes
//    again. A hole is the exactly invertible radial map r' = sqrt(r^2 + a^2), so dust parts without smearing.
//  - pushes and swirls (everything else): each particle's position is moved directly (forward), bounded to
//    less than one grid cell so a 3x3 cell search always finds it.
// Nothing pops: every cursor effect grows in over ~150 ms and settles over about a second (ilEnv).
//
// Uniforms: wavelitTint (rgb colour, a = amount) and wavelitStyle (x = size, y = speed,
// z = cursor response: 0 none / 1 gentle / ~1.7 playful, w = opacity). Output is premultiplied alpha.
(function () {
  const COMMON = `
float ilHash(vec2 p) {
  vec3 p3 = fract(vec3(p.xyx) * 0.1031);
  p3 += dot(p3, p3.yzx + 33.33);
  return fract((p3.x + p3.y) * p3.z);
}
vec2 ilHash2(vec2 p) { return vec2(ilHash(p), ilHash(p + 17.31)); }
float ilNoise(vec2 p) {
  vec2 i = floor(p), f = fract(p);
  f = f * f * (3.0 - 2.0 * f);
  return mix(mix(ilHash(i), ilHash(i + vec2(1, 0)), f.x), mix(ilHash(i + vec2(0, 1)), ilHash(i + vec2(1, 1)), f.x), f.y);
}
vec2 ilSpace(vec2 fc) { return (fc - iFocus.xy) / iFocus.z; }
float ilAmount() { return clamp(wavelitTint.a, 0.0, 1.0); }
float ilSize() { return wavelitStyle.x; }
float ilTime() { return iTime * wavelitStyle.y; }
float ilResponse() { return wavelitStyle.z; }
float ilPresence() { return iPointer.z * min(ilResponse(), 1.0); }
// Music ("Move with the music"): a clock that runs faster when the music is louder and surges on each beat, the
// beat pulse (0..1) and the loudness (0..1). All 0 / real time when music is off or nothing plays.
float ilMusic() { return ilTime() + wavelitMusic.x * wavelitStyle.y; }
float ilBeat() { return wavelitMusic.z; }
float ilAudio() { return iAudio.w * wavelitMusic.w; }
vec2 ilPtr() { return ilSpace(iPointer.xy); }
mat2 ilRot(float a) { float s = sin(a), c = cos(a); return mat2(c, s, -s, c); }
vec4 ilOut(vec3 col, float a) { a = clamp(a, 0.0, 1.0) * wavelitStyle.w; return vec4(col * a, a); }

// Grows in over 150 ms, then settles by 'life' seconds: cursor effects never pop.
float ilEnv(float age, float life) { return smoothstep(0.0, 0.15, age) * (1.0 - smoothstep(0.15, life, age)); }

// Hole k (xy = centre in focus space, z = radius): 0..15 trail points (15 = oldest), 16 the resting
// cursor, 17 a click burst.
vec3 ilHole(int k, float size, float burst) {
  if (k < 16) {
    vec4 tp = iTrail[k];
    return vec3(ilSpace(tp.xy), tp.w > 0.0 ? size * tp.w * ilEnv(tp.z, 1.4) : 0.0);
  }
  if (k == 16) return vec3(ilPtr(), size * 0.8 * iPointer.z);
  return vec3(ilSpace(iClick.xy), iClick.w > 0.0 ? burst * ilEnv(iClick.z, 1.6) : 0.0);
}
int ilOrder(int j) { return j < 16 ? 15 - j : j; }

// Where undisturbed space ends up once the holes open (forward map).
vec2 ilOpen(vec2 q, float size, float burst) {
  for (int j = 0; j <= 17; j++) {
    vec3 h = ilHole(ilOrder(j), size, burst);
    if (h.z <= 0.0) continue;
    vec2 v = q - h.xy;
    float r = length(v);
    q = h.xy + (r > 1e-6 ? v / r : vec2(1.0, 0.0)) * sqrt(r * r + h.z * h.z);
  }
  return q;
}

// The exact inverse: which undisturbed point shows at q. False inside a hole.
bool ilPart(inout vec2 q, float size, float burst) {
  for (int j = 17; j >= 0; j--) {
    vec3 h = ilHole(ilOrder(j), size, burst);
    if (h.z <= 0.0) continue;
    vec2 v = q - h.xy;
    float r2 = dot(v, v);
    if (r2 <= h.z * h.z) return false;
    q = h.xy + v * sqrt(1.0 - h.z * h.z / r2);
  }
  return true;
}

// A gentle push away from the cursor, its recent path and a click; bounded by 'limit' (< one cell).
vec2 ilPush(vec2 pos, float radius, float limit) {
  float resp = ilResponse();
  if (resp <= 0.0) return vec2(0.0);
  vec2 d = vec2(0.0);
  vec2 v = pos - ilPtr();
  d += normalize(v + 1e-5) * iPointer.z * exp(-dot(v, v) / (radius * radius));
  // Every trail point, at a quarter of the weight each: reading every 4th point made the push jump each time a
  // point was added (the set read shifted along the path ~30 times a second).
  for (int i = 0; i < 16; i++) {
    vec4 tp = iTrail[i];
    if (tp.w <= 0.0) continue;
    vec2 w = pos - ilSpace(tp.xy);
    d += normalize(w + 1e-5) * 0.25 * tp.w * ilEnv(tp.z, 1.4) * exp(-dot(w, w) / (radius * radius));
  }
  if (iClick.w > 0.0 && iClick.z < 1.6) {
    vec2 c = pos - ilSpace(iClick.xy);
    d += normalize(c + 1e-5) * 2.0 * ilEnv(iClick.z, 1.6) * exp(-dot(c, c) / (radius * radius * 4.0));
  }
  float len = length(d) * limit * 0.5 * resp;
  return len > 1e-6 ? normalize(d) * min(len, limit) : vec2(0.0);
}

// A swirl around the cursor (rotation by a distance-dependent angle; moves a point by less than its distance).
vec2 ilSwirl(vec2 pos, float radius, float angle) {
  vec2 v = pos - ilPtr();
  float a = ilPresence() * angle * exp(-dot(v, v) / (radius * radius));
  return ilPtr() + ilRot(a) * v;
}

// One layer of soft motes, found via the inverse and measured on screen (so motes near a rim stay round).
float ilMotes(vec2 p, vec2 q, float scale, float seed, float t, float radius, float density, float size, float burst) {
  vec2 drift = vec2(t * 0.016, t * 0.007);
  vec2 id = floor((q + drift) * scale);
  float h = ilHash(id + seed);
  if (h > density) return 0.0;
  vec2 off = (ilHash2(id + seed * 3.1) - 0.5) * 0.6;
  off += 0.1 * vec2(sin(t * 0.45 + h * 30.0), cos(t * 0.37 + h * 17.0));
  vec2 centre = (id + 0.5 + off) / scale - drift;
  float d = length(p - ilOpen(centre, size, burst));
  float twinkle = 0.55 + 0.45 * sin(t * (0.8 + h * 1.7) + h * 40.0);
  return smoothstep(radius, 0.0, d) * twinkle;
}
// ---- light helpers (round 10): soft highlights instead of clipped blobs
// Filmic shoulder: overlapping light rolls off softly instead of clipping into flat white.
float ilSoft(float a) { return 1.0 - exp(-max(a, 0.0)); }
// A point of light d away: a crisp core of radius r plus a soft bloom around it.
float ilGlow(float d, float r) { return smoothstep(r, r * 0.25, d) + 0.3 * exp(-d * d / (r * r * 10.0)); }
// Accumulated light (rgb = sum of colour x alpha, a = sum of alpha) out through the shoulder: premultiplied, with
// the user's opacity. The colour is the light's average, so a crowd of dim motes never turns into a white sheet.
vec4 ilOut(vec4 light) {
  float a = ilSoft(light.a);
  vec3 c = light.a > 1e-5 ? clamp(light.rgb / light.a, 0.0, 1.0) : vec3(0.0);
  return vec4(c * a, a) * wavelitStyle.w;
}
`;

  const STYLES = {
    // Sparse dust drifting in three depths, with a rare glint; the cursor parts it and the wake closes softly behind.
    stardust: COMMON + `
// Rare bright glints: a soft four-point star (diffraction spikes) that flares now and then, moving with the dust.
// One cell is enough: a glint (spikes included) is far smaller than a cell, and stays inside it.
float sdGlints(vec2 p, vec2 q, float t, float sz, float size, float burst) {
  const float scale = 5.0;
  vec2 drift = vec2(t * 0.016, t * 0.007);
  vec2 id = floor((q + drift) * scale);
  float h = ilHash(id + 71.3);
  if (h > 0.22) return 0.0;
  vec2 c = (id + 0.5 + (ilHash2(id + 4.4) - 0.5) * 0.6) / scale - drift;
  float r = 0.0035 * sz, thin = r * 0.22, len = r * 7.0;
  if (length(q - c) > len * 3.0 + 0.05) return 0.0;   // far from this cell's glint: skip the forward map
  vec2 v = p - ilOpen(c, size, burst);
  float flare = pow(0.5 + 0.5 * sin(t * (0.35 + h * 0.6) + h * 90.0), 6.0);
  float spikes = exp(-abs(v.y) / thin - v.x * v.x / (len * len)) + exp(-abs(v.x) / thin - v.y * v.y / (len * len));
  return (ilGlow(length(v), r) + spikes * 0.55) * flare;
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc), q = p;
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  float size = 0.075 * ilResponse(), burst = 0.25 * min(ilResponse(), 1.0);
  float a = 0.0, g = 0.0;
  if (ilPart(q, size, burst)) {
    float density = 0.08 + 0.3 * amt;
    a += ilMotes(p, q, 14.0, 1.0, t, 0.0042 * sz, density, size, burst) * 0.8;
    a += ilMotes(p, q, 8.0, 13.0, t * 0.8, 0.006 * sz, density * 0.6, size, burst) * 0.45;
    a += ilMotes(p, q, 24.0, 29.0, t * 1.15, 0.0026 * sz, density * 0.8, size, burst) * 0.35;   // far, fine dust
    g = sdGlints(p, q, t, sz, size, burst) * (0.5 + 0.5 * amt);
  }
  float k = 0.6 + 0.5 * amt;
  vec3 tint = wavelitTint.rgb;
  o = ilOut(vec4((tint * a + mix(tint, vec3(1.0), 0.6) * g) * k, (a + g) * k));
}`,

    // Wandering glows with a white-hot core and a warm bloom; they drift towards the cursor, circle it, and scatter on a click.
    fireflies: COMMON + `
void mainImage(out vec4 o, in vec2 fc) {
  vec2 q = ilSpace(fc);
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  vec2 c = ilPtr();
  float pres = ilPresence();
  vec3 tint = wavelitTint.rgb;
  vec3 core = mix(tint, vec3(1.0, 0.98, 0.9), 0.55);
  vec3 col = vec3(0.0);
  float a = 0.0;
  const float scale = 7.0;
  vec2 drift = vec2(t * 0.02, t * 0.012);
  vec2 id = floor((q + drift) * scale);
  for (int y = -2; y <= 2; y++)
  for (int x = -2; x <= 2; x++) {
    vec2 cell = id + vec2(float(x), float(y));
    float h = ilHash(cell + 3.7);
    if (h > 0.15 + 0.3 * amt) continue;
    vec2 home = (cell + 0.5 + (ilHash2(cell) - 0.5) * 0.8) / scale - drift;
    home += 0.06 * vec2(sin(t * (0.17 + 0.2 * h) + h * 21.0), cos(t * (0.13 + 0.2 * h) + h * 9.0));
    float pull = pres * exp(-dot(home - c, home - c) / 0.035) * min(ilResponse(), 1.4);
    float angle = t * (0.5 + 0.6 * h) + h * 6.2831;
    vec2 orbit = c + (0.035 + 0.04 * h) * vec2(cos(angle), sin(angle));
    vec2 pos = mix(home, orbit, clamp(pull * 0.9, 0.0, 0.95));
    if (iClick.w > 0.0 && iClick.z < 1.6) {   // a click scatters them
      vec2 v = pos - ilSpace(iClick.xy);
      float r = length(v);
      pos += (r > 1e-5 ? v / r : vec2(0.0)) * 0.12 * ilEnv(iClick.z, 1.6) * exp(-r * 4.0) * min(ilResponse(), 1.0);
    }
    float depth = ilHash(cell + 12.9);              // 0 = far (small, crisp) .. 1 = near (larger, softer, dimmer)
    float d = length(q - pos);
    // A slow breath: a long soft glow, then a rest, as real fireflies do.
    float breath = smoothstep(0.15, 1.0, 0.5 + 0.5 * sin(t * (0.45 + h * 0.8) + h * 50.0));
    float blink = mix(breath, 1.0, pull) * (1.0 - 0.35 * depth);
    float r = (0.0026 + 0.0024 * depth) * sz;
    float bloom = exp(-d * d / (r * r * (14.0 + 16.0 * depth))) * 0.4;
    float hot = smoothstep(r, r * 0.2, d);
    col += (tint * bloom + core * hot) * blink;
    a += (bloom + hot) * blink;
  }
  float k = 0.65 + 0.45 * amt;
  o = ilOut(vec4(col * k, a * k));
}`,

    // Faint stars with a soft bloom that link up with thin lines near the cursor.
    constellation: COMMON + `
vec2 ilStar(vec2 cell, float t) {
  vec2 p = (ilHash2(cell + 5.1) - 0.5) * 0.75;
  float h = ilHash(cell + 9.7);
  return cell + 0.5 + p + 0.08 * vec2(sin(t * 0.2 + h * 30.0), cos(t * 0.17 + h * 20.0));
}
float ilSegment(vec2 p, vec2 a, vec2 b) {
  vec2 pa = p - a, ba = b - a;
  float h = clamp(dot(pa, ba) / dot(ba, ba), 0.0, 1.0);
  return length(pa - ba * h);
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 q = ilSpace(fc);
  float amt = ilAmount(), t = ilTime(), sz = ilSize();
  float a = 0.0;
  if (ilPart(q, 0.02 * ilResponse(), 0.1 * min(ilResponse(), 1.0))) {
    float scale = 7.0 / sz;
    vec2 g = q * scale;
    vec2 id = floor(g);
    vec2 c = ilPtr() * scale;
    float pres = ilPresence();
    vec2 pts[9];
    float on[9];
    int n = 0;
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++) {
      vec2 cell = id + vec2(float(x), float(y));
      pts[n] = ilStar(cell, t);
      on[n] = step(ilHash(cell + 1.9), 0.4 + 0.35 * amt);
      n++;
    }
    for (int i = 0; i < 9; i++) {
      if (on[i] < 0.5) continue;
      float d = length(g - pts[i]) / scale;
      float near = pres * exp(-dot(pts[i] - c, pts[i] - c) / 6.0);
      a += ilGlow(d, 0.0022 + 0.0016 * near) * (0.35 + 0.65 * near);
      for (int j = i + 1; j < 9; j++) {
        if (on[j] < 0.5) continue;
        float len = length(pts[j] - pts[i]);
        if (len > 1.6) continue;
        vec2 mid = (pts[i] + pts[j]) * 0.5;
        float link = pres * exp(-dot(mid - c, mid - c) / 4.0) * smoothstep(1.6, 0.9, len);
        if (link < 0.01) continue;
        float ld = ilSegment(g, pts[i], pts[j]) / scale;
        a += (smoothstep(0.0016, 0.0, ld) + 0.25 * exp(-ld * ld / 0.00002)) * link * 0.5;
      }
    }
  }
  float k = 0.65 + 0.45 * amt;
  o = ilOut(vec4(wavelitTint.rgb * a * k, a * k));
}`,

    // Lenses of water spreading from where the cursor passes (bright inner edge, faint shadow outside); more on click.
    ripples: COMMON + `
// One refracting ring at distance d: x = light on its inner edge, y = shadow on its outer one (peak 1).
vec2 rpRing(float d, float radius, float w) {
  float x = (d - radius) / w;
  float r = -x * exp(-x * x) * 2.33;
  return vec2(max(r, 0.0), max(-r, 0.0));
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 q = ilSpace(fc);
  float amt = ilAmount(), sz = ilSize(), resp = min(ilResponse(), 1.5);
  vec2 ls = vec2(0.0);
  for (int i = 0; i < 16; i++) {
    vec4 tp = iTrail[i];
    if (tp.w <= 0.0) continue;
    float d = length(q - ilSpace(tp.xy));
    ls += rpRing(d, tp.z * 0.16 * sz, 0.005 + tp.z * 0.007) * tp.w * ilEnv(tp.z, 1.4) * 0.2;
  }
  if (iClick.w > 0.0 && iClick.z < 2.2) {
    float d = length(q - ilSpace(iClick.xy));
    float env = ilEnv(iClick.z, 2.2);
    for (int r = 0; r < 3; r++) {
      float radius = iClick.z * (0.28 - float(r) * 0.07) * sz;
      ls += rpRing(d, radius, 0.007 + iClick.z * 0.011) * env * (0.7 - float(r) * 0.18);
    }
  }
  ls += rpRing(length(q - ilPtr()), 0.035 * sz, 0.007) * iPointer.z * 0.15;
  float k = resp * (0.6 + 0.5 * amt);
  o = ilOut(vec4(wavelitTint.rgb * ls.x * k, (ls.x + ls.y * 0.7) * k));
}`,

    // Sakura petals in three depths, tumbling in 3-D on a breeze; the cursor makes a gust through the near two.
    petals: COMMON + `
// A sakura petal at v (petal units, tip up): < 0 inside. A rounded teardrop with the notch at its tip.
float ptShape(vec2 v) {
  float width = 0.58 + 0.16 * v.y;
  float d = length(vec2(v.x / max(width, 0.2), v.y)) - 1.0;
  float notch = length(v - vec2(0.0, 1.08)) - 0.3;
  return max(d, -notch);
}
// One petal from cell in layer fl (0 = near: large, a little out of focus .. 2 = far: small, crisp).
vec4 ptPetal(vec2 p, vec2 cell, float fl, float scale, vec2 motion, float t, float sz, float amt, bool gust) {
  vec2 key = cell + fl * 41.0;
  float h = ilHash(key);
  if (h > (0.1 + 0.26 * amt) * (1.0 - 0.2 * fl)) return vec4(0.0);
  vec2 pos = (cell + 0.5 + (ilHash2(key + 2.7) - 0.5) * 0.7) / scale + motion;
  pos.x += 0.025 * sin(t * (0.6 + h) + h * 20.0);
  float r = (0.016 + 0.01 * h) * sz * (1.3 - fl * 0.3);
  if (gust) pos += ilPush(pos, 0.14, 0.6 / scale);
  if (length(p - pos) > r * 3.4) return vec4(0.0);   // beyond the petal's reach
  // 3-D tumble: it turns about its long axis (narrowing to an edge, showing its back) while it spins.
  float turn = cos(t * (0.9 + h * 1.3) + h * 17.0);
  vec2 v = ilRot(t * (0.35 + h) * (h > 0.05 ? 1.0 : -1.0) + h * 6.28) * (p - pos) / r;
  v.x /= 0.35 + 0.65 * abs(turn);
  float soft = fl < 0.5 ? 0.4 : 0.12;
  float body = smoothstep(soft, -soft, ptShape(v));
  // Two tones: pale at the heart, deepening towards the tip; the back is a shade darker; a faint centre vein.
  vec3 tint = wavelitTint.rgb;
  vec3 pale = mix(tint, vec3(1.0, 0.96, 0.97), 0.55), deep = tint * vec3(1.0, 0.82, 0.88);
  vec3 shade = mix(pale, deep, smoothstep(-0.6, 1.0, v.y));
  shade *= (turn > 0.0 ? vec3(1.0) : vec3(0.86, 0.8, 0.84)) * (0.88 + 0.12 * abs(turn));
  shade *= 1.0 - 0.12 * exp(-v.x * v.x * 140.0) * smoothstep(1.0, -0.6, v.y);
  float w = body * (0.95 - fl * 0.2) * (fl < 0.5 ? 0.8 : 1.0);
  return vec4(shade * w, w);
}
vec2 ptMotion(float fl, float t) { return vec2(t * (0.034 - fl * 0.006), -t * (0.05 - fl * 0.009)); }
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  vec4 light = vec4(0.0);
  vec2 m0 = ptMotion(0.0, t), m1 = ptMotion(1.0, t), m2 = ptMotion(2.0, t);
  vec2 id0 = floor((p - m0) * 3.2), id1 = floor((p - m1) * 5.8), id2 = floor((p - m2) * 8.4);
  for (int y = -1; y <= 1; y++)
  for (int x = -1; x <= 1; x++) {
    vec2 c = vec2(float(x), float(y));
    light += ptPetal(p, id0 + c, 0.0, 3.2, m0, t, sz, amt, true);
    light += ptPetal(p, id1 + c, 1.0, 5.8, m1, t, sz, amt, true);
    light += ptPetal(p, id2 + c, 2.0, 8.4, m2, t, sz, amt, false);   // the far one drifts on, out of the cursor's reach
  }
  float k = 0.75 + 0.35 * amt;
  o = ilOut(light * k);
}`,

    // Snow in three depths (soft near flakes, crisp far ones) on gusting wind, a few catching the light; the cursor stirs
    // eddies in the near two.
    snowfall: COMMON + `
// One flake from cell (layer fl). Near layers feel the cursor; far flakes never leave their cell.
vec4 snFlake(vec2 p, vec2 cell, float fl, float scale, vec2 motion, float depth, float t, float sz, float amt, bool near) {
  vec2 key = cell + fl * 57.0;
  float h = ilHash(key);
  if (h > (0.13 + 0.3 * amt) * (1.0 - 0.45 * depth * depth)) return vec4(0.0);
  vec2 pos = (cell + 0.5 + (ilHash2(key + 4.2) - 0.5) * 0.7) / scale + motion;
  pos.x += 0.02 * depth * sin(t * (0.5 + h * 0.6) + h * 30.0);
  float r = (0.003 + 0.0028 * h) * sz * (0.6 + 2.2 * depth * depth);
  if (near) {
    pos = ilSwirl(pos, 0.12, 1.4 * min(ilResponse(), 1.5));
    if (length(p - pos) > r + 0.4 / scale) return vec4(0.0);   // the push moves it at most 0.4 / scale
    pos += ilPush(pos, 0.1, 0.4 / scale);
  }
  float flake = smoothstep(r, r * mix(0.6, 0.0, depth), length(p - pos));
  float sparkle = step(h, 0.035) * pow(0.5 + 0.5 * sin(t * (1.7 + h * 9.0) + h * 70.0), 16.0);
  float w = flake * (0.95 - 0.45 * depth * depth) * (1.0 + 1.5 * sparkle);
  return vec4(mix(wavelitTint.rgb, vec3(1.0), sparkle) * w, w);
}
// Wind: slow gusts shift a whole layer sideways (nearer layers more), so the fall breathes.
vec2 snMotion(float depth, float t) {
  float wind = (ilNoise(vec2(t * 0.06, 1.3)) - 0.5) * 0.8 * depth + t * 0.008 * depth;
  return vec2(wind, -t * (0.04 + 0.035 * depth));
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  vec4 light = vec4(0.0);
  for (int layer = 0; layer < 2; layer++) {        // near (1) and middle (0.6): a 3x3 search, they can be pushed
    float fl = float(layer), scale = 4.5 + fl * 3.2, depth = 1.0 - fl * 0.4;
    vec2 motion = snMotion(depth, t);
    vec2 id = floor((p - motion) * scale);
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++)
      light += snFlake(p, id + vec2(float(x), float(y)), fl, scale, motion, depth, t, sz, amt, true);
  }
  vec2 farMotion = snMotion(0.2, t);               // far (0.2): its own cell only
  light += snFlake(p, floor((p - farMotion) * 10.9), 2.0, 10.9, farMotion, 0.2, t, sz, amt, false);
  float k = 0.7 + 0.4 * amt;
  o = ilOut(light * k);
}`,

    // Sparks riding the heat: each flares white-gold, cools through orange to deep red, streaking along its path; the
    // near ones swirl around the cursor.
    embers: COMMON + `
// One spark from cell (layer fl, rising at 'rise'). Near sparks feel the cursor.
vec4 emSpark(vec2 p, vec2 cell, float fl, float scale, float rise, float t, float sz, float amt, bool near) {
  vec2 key = cell + 7.7 + fl * 23.0;
  float h = ilHash(key);
  if (h > (0.08 + 0.2 * amt) * (1.0 - 0.5 * fl)) return vec4(0.0);
  vec2 pos = (cell + 0.5 + (ilHash2(key) - 0.5) * 0.7) / scale + vec2(0.0, t * rise);
  float ph = t * (0.9 + h) + h * 40.0;
  // Sway, flicker in the draught, and slow turbulence that varies with height.
  pos.x += 0.03 * sin(ph) + 0.012 * sin(t * 3.1 + h * 7.0) + 0.01 * sin(pos.y * 23.0 + t * 0.9 + h * 5.0);
  if (near) {
    pos = ilSwirl(pos, 0.1, 1.8 * min(ilResponse(), 1.5));
    pos += ilPush(pos, 0.1, 0.5 / scale);
  }
  vec3 tint = wavelitTint.rgb;
  vec3 hot = mix(tint, vec3(1.0, 0.95, 0.78), 0.65), cool = tint * vec3(0.8, 0.32, 0.22);
  // Life: flare, cool, fade; then the next one rises from the same cell.
  float age = fract(t * (0.09 + 0.07 * h) + h * 7.3);
  float life = smoothstep(0.0, 0.08, age) * (1.0 - smoothstep(0.55, 1.0, age));
  vec3 heat = age < 0.35 ? mix(hot, tint, age / 0.35) : mix(tint, cool, (age - 0.35) / 0.65);
  float flicker = 0.75 + 0.25 * sin(t * (9.0 + h * 7.0) + h * 13.0);
  // Stretched along its direction of travel (mostly up, leaning with the sway).
  vec2 dir = normalize(vec2(0.015 * cos(ph) * (0.9 + h), rise + 1e-3));
  vec2 v = p - pos;
  vec2 lv = vec2(dot(v, vec2(dir.y, -dir.x)), dot(v, dir));
  float r = (0.0028 + 0.002 * h) * sz * (1.0 - fl * 0.3);
  float d = length(lv * vec2(1.0, 0.5));
  float spark = (smoothstep(r, 0.0, d) * 1.3 + 0.3 * exp(-d * d / (r * r * 14.0))) * life * flicker * (1.0 - fl * 0.35);
  return vec4(heat * spark, spark);
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  vec4 light = vec4(0.0);
  vec2 idNear = floor((p - vec2(0.0, t * 0.06)) * 8.0);
  vec2 idFar = floor((p - vec2(0.0, t * 0.045)) * 13.0);
  for (int y = -1; y <= 1; y++)
  for (int x = -1; x <= 1; x++) {
    vec2 c = vec2(float(x), float(y));
    light += emSpark(p, idNear + c, 0.0, 8.0, 0.06, t, sz, amt, true);
    light += emSpark(p, idFar + c, 1.0, 13.0, 0.045, t, sz, amt, false);   // the far layer rises behind the cursor's reach
  }
  float k = 0.65 + 0.45 * amt;
  o = ilOut(light * k);
}`,

    // Out-of-focus lights through a six-bladed aperture in two depths, with a bright rim and a slight colour fringe;
    // the near ones drift out of the cursor's way, and both slide a little against it (parallax).
    bokeh: COMMON + `
// Light through a six-bladed aperture: a softly rounded hexagon of radius r (< 0 inside).
float bkShape(vec2 v, float r) {
  vec2 a = abs(v);
  float hex = max(dot(a, vec2(0.8660254, 0.5)), a.y) - r;
  return mix(hex, length(v) - r * 1.02, 0.6);
}
// One orb from cell; near = 1 (large, soft, pushed by the cursor) or 0 (far: smaller, crisper).
vec4 bkOrb(vec2 p, vec2 cell, float near, float scale, vec2 motion, float t, float sz, float amt, bool push) {
  vec2 key = cell + 1.3 + (1.0 - near) * 38.0;
  float h = ilHash(key);
  if (h > (0.2 + 0.3 * amt) * (0.7 + 0.3 * near)) return vec4(0.0);
  vec2 pos = (cell + 0.5 + (ilHash2(key + 6.6) - 0.5) * 0.5) / scale + motion;
  pos += 0.03 * vec2(sin(t * 0.13 + h * 9.0), cos(t * 0.11 + h * 7.0));
  float r = (0.03 + 0.04 * h) * sz * (0.5 + 0.8 * near);
  if (push) {
    if (length(p - pos) > r * 1.2 + 0.08) return vec4(0.0);   // the push moves it at most 0.08: it can't reach p
    pos += ilPush(pos, 0.2, 0.08);
  }
  vec2 v = ilRot(1.3 - near) * (p - pos);
  float blur = r * (0.07 + 0.2 * near);
  float shape = bkShape(v, r);
  // A slight chromatic fringe: red focuses a touch wider, blue a touch tighter.
  // (The shape's distance is linear in r, so a radius 2.5% wider or narrower is the same field shifted.)
  vec3 disc = smoothstep(vec3(blur), vec3(-blur), shape - vec3(0.025, 0.0, -0.025) * r);
  float rim = smoothstep(-r * 0.3, -blur * 0.5, shape) * disc.g;
  float breathe = 0.65 + 0.35 * sin(t * 0.3 + h * 20.0);
  vec3 hue = wavelitTint.rgb * (0.75 + 0.25 * cos(6.2831 * (h + vec3(0.0, 0.2, 0.4))));
  float w = (0.15 + 0.05 * near) * breathe;
  return vec4(hue * (disc * w + rim * 0.09 * breathe), disc.g * w + rim * 0.09 * breathe);
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  vec2 par = ilPtr() * ilPresence() * 0.02;
  vec2 drift = vec2(t * 0.01, t * 0.006);
  vec2 mNear = drift - par, mFar = drift * 0.6;
  vec2 idNear = floor((p - mNear) * 2.4), idFar = floor((p - mFar) * 4.4);
  vec4 light = vec4(0.0);
  for (int y = -1; y <= 1; y++)
  for (int x = -1; x <= 1; x++) {
    vec2 c = vec2(float(x), float(y));
    light += bkOrb(p, idNear + c, 1.0, 2.4, mNear, t, sz, amt, true);
    light += bkOrb(p, idFar + c, 0.0, 4.4, mFar, t, sz, amt, false);
  }
  float k = 0.7 + 0.4 * amt;
  o = ilOut(light * k);
}`,

    // A soft lantern light that follows the cursor: a lens ring with a spectral rim, a faint reflected ghost and a glowing wake.
    halo: COMMON + `
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), sz = ilSize();
  float pres = iPointer.z;
  vec3 tint = wavelitTint.rgb;
  vec2 v = p - ilPtr();
  float r2 = dot(v, v) / (sz * sz);
  float glow = pres * (0.24 * exp(-r2 / 0.005) + 0.07 * exp(-r2 / 0.05));
  vec3 col = tint * glow;
  float a = glow;
  // The lens ring: each colour focuses at a slightly different radius.
  vec3 x = (sqrt(r2) - 0.045 * vec3(1.04, 1.0, 0.96)) / 0.0035;
  vec3 ring = pres * 0.11 * exp(-x * x);
  col += mix(vec3(1.0), tint, 0.4) * ring;
  a += dot(ring, vec3(0.3333));
  // A faint ghost reflected through the middle of the screen, as a real lens shows.
  vec2 gv = p + ilPtr() * 0.55;
  float ghost = pres * 0.05 * exp(-dot(gv, gv) / (0.0012 * sz * sz));
  col += tint * vec3(0.8, 0.9, 1.0) * ghost;
  a += ghost;
  for (int i = 0; i < 16; i++) {
    vec4 tp = iTrail[i];
    if (tp.w <= 0.0) continue;
    vec2 w = p - ilSpace(tp.xy);
    float wake = 0.03 * tp.w * ilEnv(tp.z, 1.0) * exp(-dot(w, w) / (0.004 * sz * sz));
    col += tint * wake;
    a += wake;
  }
  if (iClick.w > 0.0 && iClick.z < 1.2) {
    vec2 c = p - ilSpace(iClick.xy);
    float flash = 0.25 * ilEnv(iClick.z, 1.2) * exp(-dot(c, c) / (0.02 * sz * sz));
    col += tint * flash;
    a += flash;
  }
  float k = min(ilResponse(), 1.5) * (0.65 + 0.45 * amt);
  o = ilOut(vec4(col * k, a * k));
}`,

    // The cursor draws a fading, softly iridescent ribbon of light with a faint glow around it.
    silk: COMMON + `
float ilSeg(vec2 p, vec2 a, vec2 b) {
  vec2 pa = p - a, ba = b - a;
  float h = clamp(dot(pa, ba) / max(dot(ba, ba), 1e-8), 0.0, 1.0);
  return length(pa - ba * h);
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), sz = ilSize(), t = ilTime();
  vec3 col = vec3(0.0);
  float a = 0.0;
  vec2 prev = ilPtr();
  for (int i = 0; i < 16; i++) {
    vec4 tp = iTrail[i];
    if (tp.w <= 0.0) break;
    vec2 cur = ilSpace(tp.xy);
    // Fades out by 0.5 s: while the cursor moves, points leave the trail after 0.53 s or more, so the ribbon's tail
    // never snaps off.
    float fade = 1.0 - smoothstep(0.0, 0.5, tp.z);
    float w = 0.0045 * sz * (0.35 + 0.65 * fade);
    float s = ilSeg(p, prev, cur) / w;
    float g = (exp(-s * s) + 0.18 * exp(-s * s / 16.0)) * fade * smoothstep(0.0, 0.1, tp.z + 0.05);
    vec3 hue = 0.6 + 0.4 * cos(6.2831 * (float(i) * 0.04 + t * 0.05 + vec3(0.0, 0.33, 0.67)));
    col += mix(wavelitTint.rgb, hue, 0.45) * g;
    a += g;
    prev = cur;
  }
  float k = (0.7 + 0.45 * amt) * min(ilResponse(), 1.5);
  o = ilOut(vec4(col * k, a * k));
}`,

    // Two faint curtains of light across the top of the screens, hanging in folds with fine rays, swaying away from the cursor.
    aurora: COMMON + `
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilTime(), sz = ilSize();
  float top = (iResolution.y - iFocus.y) / iFocus.z;     // the canvas top, in focus units
  float y = top - p.y;                                   // distance down from the top
  vec2 v = p - ilPtr();
  // Continuous through the cursor (sign(v.x) here cut the curtain with a hard seam), and gentle enough that the
  // curtain never folds over itself.
  float sway = ilPresence() * 0.9 * v.x * exp(-v.x * v.x / 0.03) * exp(-v.y * v.y / 0.12);
  float x = (p.x - sway) / sz;
  // The near curtain (the overlay's colour), hanging in slow folds with two sizes of rays.
  float y1 = y + 0.06 * sin(x * 2.3 + t * 0.09);
  float b1 = ilNoise(vec2(x * 3.0 + t * 0.05, t * 0.07)) * 0.6 + ilNoise(vec2(x * 7.0 - t * 0.08, 3.0)) * 0.4;
  float rays1 = 0.55 + 0.3 * ilNoise(vec2(x * 40.0, t * 0.2)) + 0.15 * ilNoise(vec2(x * 110.0, t * 0.35));
  float c1 = smoothstep(0.35, 0.75, b1) * rays1 * exp(-y1 * 2.6) * smoothstep(0.0, 0.08, y1);
  // A fainter violet curtain further back and higher up.
  float y2 = y - 0.06;
  float b2 = ilNoise(vec2(x * 2.2 - t * 0.04 + 9.0, t * 0.05 + 4.0)) * 0.65 + ilNoise(vec2(x * 5.0 + t * 0.06, 7.0)) * 0.35;
  float rays2 = 0.6 + 0.4 * ilNoise(vec2(x * 60.0 + 3.0, t * 0.15));
  float c2 = smoothstep(0.4, 0.8, b2) * rays2 * exp(-y2 * 3.6) * smoothstep(0.0, 0.12, y2) * 0.6;
  vec3 near = mix(wavelitTint.rgb, vec3(0.55, 0.35, 1.0), smoothstep(0.1, 0.5, y1));
  vec3 far = mix(vec3(0.75, 0.35, 1.0), wavelitTint.rgb, 0.25);
  float k = 0.24 + 0.3 * amt;
  float lightA = (c1 + c2) * k;
  float soft = lightA > 1e-5 ? ilSoft(lightA) / lightA : 1.0;   // the shoulder, keeping the glow's colour
  o = vec4((near * c1 + far * c2) * k * soft, lightA * soft * 0.85) * wavelitStyle.w;
}`,

    // A cinematic finish: fine full-resolution film grain, a soft vignette and a slow warm light leak. Not interactive.
    cinematic: COMMON + `
void mainImage(out vec4 o, in vec2 fc) {
  float amt = ilAmount();
  vec2 uv = fc / iResolution.xy;
  float aspect = iResolution.x / iResolution.y;
  vec2 c = (uv - 0.5) * vec2(aspect, 1.0) / max(aspect, 1.0);
  float vig = pow(smoothstep(0.2, 1.05, length(c) * 1.1), 1.6) * (0.2 + 0.32 * amt);
  // Grain: two hashes averaged (closer to real film than flat noise), a new pattern 24 times a second.
  vec2 seed = floor(fc) + floor(iTime * 24.0) * vec2(17.0, 31.0);
  float g = (ilHash(seed) + ilHash(seed + 91.7)) * 0.5 - 0.5;
  float grain = g * (0.05 + 0.08 * amt);
  float t = iTime * 0.02 * wavelitStyle.y;
  vec2 lp = vec2(0.08 + 0.06 * sin(t), 0.9 + 0.05 * cos(t * 0.7));
  vec2 ld = (uv - lp) * vec2(aspect, 1.0);
  float leak = exp(-dot(ld, ld) * 3.0) * (0.06 + 0.1 * amt) * (0.7 + 0.3 * sin(t * 3.0));
  vec3 light = mix(vec3(1.0, 0.55, 0.25), wavelitTint.rgb, 0.3) * leak + vec3(max(grain, 0.0));
  float dark = vig + max(-grain, 0.0);
  o = vec4(light, clamp(dark, 0.0, 1.0)) * wavelitStyle.w;
}`,


    // Resonant Stardust (music): dust that buzzes with the treble, is pushed by a shockwave on each kick
    // (from the cursor while it's on the desktop), glows with loudness and gathers into Chladni figures on
    // sustained notes. The helpers below are kept identical to BuiltInShaders.ResonanceLib (a test checks).
    resonance: COMMON + `
float rsHash(vec2 p) { vec3 p3 = fract(vec3(p.xyx) * 0.1031); p3 += dot(p3, p3.yzx + 33.33); return fract((p3.x + p3.y) * p3.z); }
// Sustained, tonal music gathers the dust; drums and silence let it drift.
float rsGather() { return iAudioPresence * smoothstep(0.1, 0.32, iAudio.y * 0.8 + iAudio.z * 0.4) * (1.0 - 0.5 * iBeat.x); }
vec3 rsTint(float brightness) { return mix(vec3(1.0, 0.7, 0.42), vec3(0.72, 0.84, 1.0), smoothstep(0.3, 0.65, brightness)); }

// Chladni plate f = cos(nπx)cos(mπy) − cos(mπx)cos(nπy) and its gradient (analytic, plate units).
vec3 rsPlate(vec2 q, float n, float m) {
    const float PI = 3.14159265;
    float a = n * PI, b = m * PI;
    float cax = cos(a * q.x), sax = sin(a * q.x), cbx = cos(b * q.x), sbx = sin(b * q.x);
    float cay = cos(a * q.y), say = sin(a * q.y), cby = cos(b * q.y), sby = sin(b * q.y);
    float f = cax * cby - cbx * cay;
    vec2 g = vec2(-a * sax * cby + b * sbx * cay, -b * cax * sby + a * cbx * say);
    return vec3(f, g);
}

// Brightness of the dust at p (focus units). centre = where shockwaves start.
float rsDust(vec2 p, vec2 centre, float sizeScale, float density, float t) {
    float treble = iAudio.z, level = iAudio.w, pres = iAudioPresence;
    float since = iBeat.y;
    float ring = since * 0.85;
    float ringAmp = pres * exp(-since * 2.4) * step(since, 3.0);
    float gather = rsGather();
    float n = 2.0 + iCentroid * 5.0, m = n + 1.35;
    float a = 0.0;
    for (int layer = 0; layer < 2; layer++) {
        float scale = layer == 0 ? 44.0 : 26.0;
        float seed = float(layer) * 31.7;
        vec2 id0 = floor(p * scale);
        for (int j = -1; j <= 1; j++) {
            for (int i = -1; i <= 1; i++) {
                vec2 id = id0 + vec2(float(i), float(j));
                float h = rsHash(id + seed);
                if (h > density) continue;
                vec2 pos = (id + 0.5 + (vec2(rsHash(id + seed + 7.3), rsHash(id + seed + 1.9)) - 0.5) * 0.78) / scale;
                pos += 0.14 / scale * vec2(sin(t * 0.31 + h * 20.0), cos(t * 0.27 + h * 13.0));
                // Buzz: treble shakes every mote in place, each with its own phase.
                pos += treble * treble * 0.12 / scale * vec2(sin(t * 37.0 + h * 91.0), cos(t * 31.0 + h * 57.0));
                // Shockwave from the kick, then the dust settles back.
                vec2 rel = pos - centre;
                float r = length(rel);
                pos += (r > 1e-5 ? rel / r : vec2(0.0)) * ringAmp * 0.45 / scale * exp(-pow((r - ring) / 0.07, 2.0));
                // Cymatics: a bounded Newton step towards the plate's nodal line.
                float near = 1.0;
                if (gather > 0.01) {
                    vec3 pl = rsPlate(pos / 0.6, n, m);
                    vec2 grad = pl.yz / 0.6;
                    vec2 stepv = -pl.x * grad / max(dot(grad, grad), 1e-3);
                    float len = length(stepv), lim = 0.32 / scale;
                    pos += (len > lim ? stepv * lim / len : stepv) * gather;
                    near = mix(1.0, 0.18 + 1.5 * exp(-abs(pl.x) * 7.0), gather);
                }
                float d = length(p - pos);
                float rad = (layer == 0 ? 0.0024 : 0.0036) * sizeScale * (1.0 + 0.5 * level);
                float twinkle = 0.6 + 0.4 * sin(t * (0.7 + h * 1.9) + h * 40.0);
                a += (smoothstep(rad, 0.0, d) + exp(-d * d / (rad * rad * 6.0)) * 0.25 * (0.3 + level)) * near * twinkle * (layer == 0 ? 1.0 : 0.6);
            }
        }
    }
    return a;
}

void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  vec2 centre = ilPtr() * clamp(iPointer.z * 1.5, 0.0, 1.0);
  float a = rsDust(p, centre, ilSize(), 0.25 + 0.5 * ilAmount(), ilTime());
  float n = 2.0 + iCentroid * 5.0;
  a += rsGather() * exp(-abs(rsPlate(p / 0.6, n, n + 1.35).x) * 10.0) * 0.1;
  o = ilOut(wavelitTint.rgb * rsTint(iCentroid), a * (0.85 + 0.5 * iAudio.w + 0.2 * iBeat.x));
}`,

    // Light Rays: soft shafts of light falling from above with dust drifting in them; they lean towards the cursor and
    // brighten with the music.
    lightrays: COMMON + `
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  float top = (iResolution.y - iFocus.y) / iFocus.z;
  // The light comes from above the top edge, left of centre, and fans out from there.
  vec2 src = vec2(-0.35 + 0.08 * sin(t * 0.05), top + 0.6);
  vec2 aim = normalize(mix(vec2(0.0, -1.0), normalize(ilPtr() - src + vec2(1e-4)), 0.35 * ilPresence()));
  vec2 d = p - src;
  float dist = length(d);
  float ang = atan(d.x, -d.y) - atan(aim.x, -aim.y);
  // Broad beams from slow noise across the angle, finer streaks inside them.
  float beams = ilNoise(vec2(ang * 7.0 / sz + t * 0.04, 1.7)) * 0.65 + ilNoise(vec2(ang * 19.0 / sz - t * 0.07, 5.3)) * 0.35;
  float shaft = smoothstep(0.42, 0.85, beams);
  float spread = exp(-ang * ang * 2.2);
  float fall = exp(-max(dist - 0.6, 0.0) * 0.9) * smoothstep(0.3, 0.9, dist);
  float light = shaft * spread * fall;
  // Dust drifting through the light (only visible inside a shaft).
  vec2 dq = p * 18.0 / sz + vec2(t * 0.15, -t * 0.08);
  vec2 id = floor(dq);
  float h = ilHash(id + 3.3);
  vec2 off = ilHash2(id + 8.1) - 0.5;
  float mote = h < 0.35 ? smoothstep(0.08, 0.0, length(fract(dq) - 0.5 - off * 0.6)) * (0.5 + 0.5 * sin(t + h * 40.0)) : 0.0;
  float loud = 1.0 + 0.6 * ilAudio() + 0.25 * ilBeat();
  float a = (light * (0.12 + 0.18 * amt) + mote * light * 0.9) * loud;
  o = ilOut(vec4(mix(wavelitTint.rgb, vec3(1.0), 0.2) * a, a));
}`,

    // Droplets: beads of water on misted glass, and drops that slide down in fits and starts leaving a wet trail; the
    // cursor wipes a clear streak through the mist, which fogs back.
    droplets: COMMON + `
// A bead of water at v (radius r): x = light (a highlight and a bright lower crescent), y = shadow (its dark rim).
vec2 drBead(vec2 v, float r) {
  vec2 u = v / r;
  float d = length(u);
  float body = smoothstep(1.0, 0.82, d);
  float rim = smoothstep(0.55, 0.98, d) * body;
  vec2 hs = u - vec2(-0.32, 0.36);
  float spec = exp(-dot(hs, hs) * 10.0) * 1.2;
  float crescent = smoothstep(0.3, 0.95, -u.y) * body * 0.5;
  return vec2((spec + crescent) * body, rim * 0.3 + body * 0.03);
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilTime(), sz = ilSize();
  float top = (iResolution.y - iFocus.y) / iFocus.z;
  vec2 ls = vec2(0.0);
  // Beads clinging to the glass.
  const float scale = 26.0;
  vec2 id0 = floor(p * scale / sz);
  for (int j = -1; j <= 1; j++)
  for (int i = -1; i <= 1; i++) {
    vec2 id = id0 + vec2(float(i), float(j));
    float h = ilHash(id + 2.9);
    if (h > 0.14 + 0.22 * amt) continue;
    vec2 c = (id + 0.5 + (ilHash2(id + 5.7) - 0.5) * 0.5) * sz / scale;
    float rh = ilHash(id + 9.1);
    float r = (0.08 + 0.3 * rh * rh) * sz / scale;
    ls += drBead(p - c, r);
  }
  // Drops sliding down in fits and starts, each leaving a thin wet trail; they wrap round below the canvas.
  const float lanes = 7.0;
  float span = iResolution.y / iFocus.z + 0.4;
  float cx0 = floor(p.x * lanes / sz);
  for (int i = -1; i <= 1; i++) {
    float cx = cx0 + float(i);
    float h = ilHash(vec2(cx, 41.0));
    if (h > 0.25 + 0.35 * amt) continue;
    float x = (cx + 0.5 + (ilHash(vec2(cx, 7.0)) - 0.5) * 0.5) * sz / lanes;
    float s = t * (0.05 + 0.07 * h) + h * 9.0;
    s += 0.14 * sin(s * 6.0);
    float y = top + 0.15 - fract(s / span) * span;
    float r = (0.006 + 0.006 * h) * sz;
    vec2 v = p - vec2(x + 0.004 * sin(s * 11.0 + h * 5.0), y);
    v.y *= 0.85;
    ls += drBead(v, r) * 1.2;
    float above = p.y - y;
    float tx = (p.x - x) / (0.0016 * sz);
    float wet = exp(-tx * tx) * smoothstep(0.0, 0.01, above) * (1.0 - smoothstep(0.0, 0.35, above));
    ls += vec2(0.25, 0.35) * wet;
  }
  // The mist, and the cursor's path wiping it (and the beads) clear for a moment.
  float mist = 0.035 + 0.05 * amt;
  float wiped = 0.0;
  if (ilResponse() > 0.0) {
    // Every point (every 2nd made the wiped path step as points were added); the wipe settles by 0.5 s, before a
    // point leaves the trail, so it never snaps back.
    for (int k = 0; k < 16; k++) {
      vec4 tp = iTrail[k];
      if (tp.w <= 0.0) continue;
      vec2 w = p - ilSpace(tp.xy);
      wiped = max(wiped, exp(-dot(w, w) / (0.0014 * sz * sz * min(ilResponse(), 1.5))) * ilEnv(tp.z, 0.5));
    }
  }
  float keep = (1.0 - wiped) * (0.7 + 0.4 * amt);
  vec3 tint = wavelitTint.rgb;
  o = ilOut(vec4(tint * (ls.x + mist * 0.9) * keep, (ls.x + ls.y + mist) * keep));
}`,

    // Velocity: fine speed streaks rushing out from the middle of the screens towards the edges, as at racing speed;
    // they bend around the cursor and surge on the beat.
    velocity: COMMON + `
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  vec2 v = p - ilPtr();
  p -= normalize(v + 1e-5) * ilPresence() * min(ilResponse(), 1.5) * 0.05 * exp(-dot(v, v) / 0.02);
  float r = length(p);
  float ang = atan(p.y, p.x) / 6.2831853 + 0.5;
  const float lanes = 160.0;
  float lane = floor(ang * lanes);
  float a = 0.0;
  for (int k = 0; k < 2; k++) {                   // two streaks per lane, half a cycle apart
    float fk = float(k);
    float h = ilHash(vec2(lane, 3.1 + fk * 7.0));
    if (h > 0.25 + 0.4 * amt) continue;
    float centre = (lane + 0.5 + (ilHash(vec2(lane, 9.4 + fk)) - 0.5) * 0.6) / lanes;
    float across = (ang - centre) * 6.2831853 * r;
    float phase = fract(t * (0.22 + 0.25 * h) + h * 13.0 + fk * 0.5);
    float head = 0.12 * exp(phase * 2.8);         // it speeds up as it nears the edges
    float len = head * (0.18 + 0.25 * h) * sz;
    float along = (head - r) / len;               // 0 at the head, 1 at the tail
    float body = smoothstep(-0.05, 0.0, along) * (1.0 - smoothstep(0.0, 1.0, along)) * (1.0 - 0.6 * clamp(along, 0.0, 1.0));
    float w = 0.0009 * sz * (0.6 + r * 1.2);
    a += exp(-across * across / (w * w)) * body * smoothstep(0.0, 0.15, phase) * (1.0 - smoothstep(0.75, 1.0, phase));
  }
  a *= smoothstep(0.12, 0.6, r) * (0.55 + 0.5 * amt) * (1.0 + 0.6 * ilBeat());
  o = ilOut(vec4(mix(wavelitTint.rgb, vec3(1.0), 0.35) * a, a));
}`,

    // Arc Sparks: thin electric arcs that crackle and fork here and there; one reaches for the cursor, a click
    // discharges, and with the music on they fire on the beat.
    sparks: COMMON + `
// Distance from p to a jagged arc from a to b; seed picks its shape and it crackles as t moves on.
float skArc(vec2 p, vec2 a, vec2 b, float seed, float t) {
  vec2 ab = b - a;
  float l2 = max(dot(ab, ab), 1e-6);
  float s = clamp(dot(p - a, ab) / l2, 0.0, 1.0);
  vec2 n = vec2(-ab.y, ab.x) / sqrt(l2);
  // Straight segments between random kinks (linear, not smooth, so it reads as lightning), re-drawn as it crackles.
  float flick = floor(t * 18.0);
  float s1 = s * 7.0, s2 = s * 19.0;
  float k1 = mix(ilHash(vec2(floor(s1), seed + flick)), ilHash(vec2(floor(s1) + 1.0, seed + flick)), fract(s1));
  float k2 = mix(ilHash(vec2(floor(s2), seed - flick)), ilHash(vec2(floor(s2) + 1.0, seed - flick)), fract(s2));
  float jag = (k1 - 0.5) * 0.75 + (k2 - 0.5) * 0.3;
  vec2 q = a + ab * s + n * jag * sqrt(l2) * 0.35 * sin(3.14159 * s);
  return length(p - q);
}
void mainImage(out vec4 o, in vec2 fc) {
  vec2 p = ilSpace(fc);
  float amt = ilAmount(), t = ilMusic(), sz = ilSize();
  float w = 0.0016 * sz;
  float g = 0.0;
  for (int k = 0; k < 4; k++) {
    float fk = float(k);
    float slot = t * (0.6 + 0.25 * fk) + fk * 0.37;
    float epoch = floor(slot), life = fract(slot);
    if (k < 3 && ilHash(vec2(epoch, fk + 2.2)) > 0.3 + 0.5 * amt) continue;   // not every slot fires
    vec2 r1 = ilHash2(vec2(epoch, fk * 13.1)), r2 = ilHash2(vec2(epoch + 7.7, fk * 5.3));
    vec2 dir = vec2(cos(r2.x * 6.2831), sin(r2.x * 6.2831));
    vec2 a = (r1 - 0.5) * vec2(1.6, 0.9);
    vec2 b = a + dir * (0.08 + 0.18 * r2.y) * sz;
    // The first slot reaches for the cursor while it's on the desktop.
    float reach = k == 0 ? ilPresence() * min(ilResponse(), 1.0) : 0.0;
    a = mix(a, ilPtr() + dir * 0.22 * sz, reach);
    b = mix(b, ilPtr(), reach);
    float env = exp(-life * 7.0) * (0.6 + 0.4 * sin(life * 90.0 + fk)) * (1.0 + 1.2 * ilBeat());
    if (k == 3) env = ilBeat();                    // the fourth fires on the beat (only with the music on)
    if (env < 0.01) continue;
    float d = skArc(p, a, b, epoch * 3.1 + fk, t);
    vec2 m = mix(a, b, 0.35 + 0.3 * r1.y);         // a fork splits off part-way along
    d = min(d, skArc(p, m, m + ilRot(r1.x > 0.5 ? 0.7 : -0.7) * (b - a) * 0.45, epoch * 1.7 + fk + 9.0, t) * 1.4);
    g += env * (1.6 * exp(-d * d / (w * w)) + 0.3 * exp(-d * d / (w * w * 36.0)));
  }
  // A click discharges: three arcs leap out from it.
  if (iClick.w > 0.0 && iClick.z < 0.8 && ilResponse() > 0.0) {
    vec2 c = ilSpace(iClick.xy);
    float env = ilEnv(iClick.z, 0.8);
    float turn = ilHash(iClick.xy) * 6.2831;
    for (int k = 0; k < 3; k++) {
      float ang = float(k) * 2.094 + turn;
      float d = skArc(p, c, c + vec2(cos(ang), sin(ang)) * 0.16 * sz, float(k) * 4.3 + turn, t + iClick.z);
      g += env * (exp(-d * d / (w * w)) + 0.3 * exp(-d * d / (w * w * 36.0)));
    }
  }
  float k2 = 0.7 + 0.4 * amt;
  o = ilOut(vec4(mix(wavelitTint.rgb, vec3(1.0), 0.6) * g * k2, g * k2));
}`,
  };

  // "Natural" colours: each overlay's own light.
  const DEFAULT_TINT = {
    stardust: [1.0, 0.95, 0.86],
    fireflies: [1.0, 0.82, 0.38],
    constellation: [0.78, 0.88, 1.0],
    ripples: [0.9, 0.96, 1.0],
    petals: [1.0, 0.76, 0.85],
    snowfall: [0.95, 0.97, 1.0],
    embers: [1.0, 0.62, 0.25],
    bokeh: [1.0, 0.85, 0.7],
    halo: [1.0, 0.93, 0.8],
    silk: [0.85, 0.9, 1.0],
    aurora: [0.35, 1.0, 0.7],
    cinematic: [1.0, 1.0, 1.0],
    resonance: [1.0, 1.0, 1.0],
    lightrays: [1.0, 0.92, 0.75],
    droplets: [0.85, 0.92, 1.0],
    velocity: [0.85, 0.92, 1.0],
    sparks: [0.6, 0.8, 1.0],
  };

  function parseColor(value, style) {
    const m = typeof value === 'string' && /^#([0-9a-f]{6})$/i.exec(value);
    if (!m) return DEFAULT_TINT[style] || [1, 1, 1];
    const n = parseInt(m[1], 16);
    return [((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
  }

  const RESPONSE = { none: 0, gentle: 1, playful: 1.7 };
  // Overlays render at up to 0.75 of the window's resolution (cheap, and soft light hides it); film grain must be
  // pixel-sharp whatever the render scale, or it turns into blotches.
  const FIXED_SCALE = { cinematic: 1 };
  // Overlays that change little between frames with the cursor away and no music (measured at 1080p: 99.9% of pixels
  // change by at most 15/255 per 1/37.5 s), so the page may render them at its calm rate. Petals, Snowfall and
  // Velocity move too fast for that; Studio overlays are unknown, so they always run at full rate.
  const CALM = new Set(['stardust', 'fireflies', 'constellation', 'ripples', 'embers', 'bokeh', 'halo', 'silk', 'aurora',
    'cinematic', 'resonance', 'lightrays', 'droplets', 'sparks']);
  const num = (v, fallback) => (v !== undefined && v !== null && Number.isFinite(Number(v)) ? Math.min(1, Math.max(0, Number(v))) : fallback);

  // One overlay canvas above the wallpaper. Runs at the wallpaper's own rate (Pristine by default), raised
  // to at least 60 fps while the cursor is about, and never above 0.75 render scale.
  // Overlays made in the Studio arrive as GLSL (data, only ever given to gl.shaderSource) and run after
  // the same helpers as the built-in styles.
  const MAX_CUSTOM = 64 * 1024;
  const customCode = (code) => (typeof code === 'string' && code.length > 0 && code.length <= MAX_CUSTOM ? COMMON + code : null);

  function create(settings, container, timeline, getOptions, getView, getPixelSize) {
    const style = settings && settings.style;
    const code = STYLES[style] || (typeof style === 'string' && style.startsWith('custom-') ? customCode(settings.code) : null);
    if (!code) return null;
    const tint = parseColor(settings.color, style);
    const amount = num(settings.amount, 0.35);
    const uniforms = [
      0.6 + num(settings.size, 0.5),                                     // size 0.6 .. 1.6
      0.4 + num(settings.speed, 0.5) * 1.2,                              // speed 0.4 .. 1.6
      RESPONSE[settings.response] !== undefined ? RESPONSE[settings.response] : 1,
      0.15 + num(settings.opacity, 1) * 0.85,                            // opacity 0.15 .. 1
    ];
    // "Music": any overlay swells gently with the music (size and opacity follow loudness and the beat), and the
    // particle overlays move on the music clock (ilMusic: petals fall faster on a kick, snow drifts with the volume).
    // Density never changes, so no particle pops in or out; silence leaves the user's settings as they are.
    const music = !!settings.music && !!window.WavelitAudio;
    const swelled = new Float32Array(4);
    const musicStyle = () => {
      const s = window.WavelitAudio.sample();
      const lift = s.presence * (0.55 * s.audio[3] + 0.4 * s.beat[0]);
      swelled[0] = uniforms[0] * (1 + 0.28 * lift);
      swelled[1] = uniforms[1];
      swelled[2] = uniforms[2];
      swelled[3] = Math.min(1, uniforms[3] * (1 - 0.25 * s.presence + 0.5 * lift));
      return swelled;
    };
    const canvas = document.createElement('canvas');
    canvas.className = 'layer overlay interactive';
    container.appendChild(canvas);
    // Rebuilt only when the page's options or the cursor activity change (this runs every frame).
    let cached = null, cachedFrom = null, cachedActive = null;
    const layerOptions = () => {
      const o = getOptions();
      const active = !!(uniforms[2] > 0 && window.WavelitPointer && window.WavelitPointer.isActive());
      if (o !== cachedFrom || active !== cachedActive) {
        cachedFrom = o;
        cachedActive = active;
        cached = Object.assign({}, o, { fps: active ? Math.max(60, o.fps || 30) : o.fps || 30, scale: FIXED_SCALE[style] || Math.min(o.scale || 1, 0.75) });
      }
      return cached;
    };
    const program = {
      name: 'overlay-' + style,
      overlay: true,
      calm: CALM.has(style),
      tint: () => [tint[0], tint[1], tint[2], amount],
      style: music ? musicStyle : () => uniforms,
      // Audio overlays (resonance, Studio music overlays) always listen; the others only with "Move with the music".
      music: music || (settings.audioStyle === true),
      passes: [{ type: 'image', code, inputs: [] }],
      params: Array.isArray(settings.params) ? settings.params.slice(0, 4) : undefined,   // Studio sliders
    };
    const runtime = new window.WavelitShaderRuntime(canvas, program, layerOptions, getPixelSize, getView, timeline);
    return {
      style,
      runtime,   // for the headless renderers (thumbnails, checks)
      key: JSON.stringify(settings),
      start: () => runtime.start(),
      stop: () => runtime.stop(),
      resize: () => runtime.resize(),
      dispose: () => { runtime.dispose(); canvas.remove(); },
    };
  }

  window.WavelitInteractive = {
    styles: Object.keys(STYLES),
    /** GLSL of a style (used by the shader test harness). */
    code: (style) => STYLES[style] || null,
    /** Full GLSL of a Studio overlay: the shared helpers plus its code. */
    customCode,
    /** The shared helpers alone (the Studio compiles them as a common pass, so errors point at the user's lines). */
    common: COMMON,
    create,
  };
})();
