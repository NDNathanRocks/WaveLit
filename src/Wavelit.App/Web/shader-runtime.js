'use strict';

// Shadertoy-compatible WebGL2 runtime: Common + Buffer A–D (ping-pong float targets) + Image,
// texture and keyboard inputs, FPS cap and render-scale for low GPU cost.
// Canvas-aware: in Extend mode the image pass sees the whole multi-display canvas as iResolution and
// fragCoord, while this window only draws its slice. Wavelit extras (ignored by Shadertoy code):
//   iFocus    xy = where the subject belongs (primary display centre), z = that display's short side
//   iViewport this window's slice of the canvas (x, y, width, height), all in fragCoord pixels
//   iPointer, iClick, iTrail  the cursor over the desktop (see pointer.js); iMouse follows Shadertoy
//   iAudio, iBeat, iSpectrum, iPeaks, iCentroid, iAudioPresence  the music playing (see audio.js)
//   iParams   the shader's own sliders (a "// @params" first line; defaults when absent)
// Shader source arrives as data (web message) and is only ever passed to gl.shaderSource.
(function () {
  const VERTEX = `#version 300 es
in vec2 wavelitPos;
void main() { gl_Position = vec4(wavelitPos, 0.0, 1.0); }`;

  const HEADER = `#version 300 es
precision highp float;
precision highp int;
precision highp sampler2D;
uniform vec3 iResolution;
uniform float iTime;
uniform float iTimeDelta;
uniform float iFrameRate;
uniform int iFrame;
uniform float iChannelTime[4];
uniform vec3 iChannelResolution[4];
uniform vec4 iMouse;
uniform vec4 iDate;
uniform float iSampleRate;
uniform sampler2D iChannel0;
uniform sampler2D iChannel1;
uniform sampler2D iChannel2;
uniform sampler2D iChannel3;
uniform vec3 iFocus;
uniform vec4 iViewport;
uniform vec2 wavelitOffset;
uniform vec4 iPointer;
uniform vec4 iClick;
uniform vec4 iTrail[16];
uniform vec4 wavelitTint;
uniform vec4 wavelitStyle;
uniform vec4 iAudio;
uniform vec4 iBeat;
uniform vec4 iSpectrum[16];
uniform vec4 iPeaks[16];
uniform float iCentroid;
uniform float iAudioPresence;
uniform vec4 wavelitMusic;
uniform vec4 iParams;
out vec4 wavelitFragColor;
`;

  const FOOTER_BUFFER = `
void main() {
  vec4 color = vec4(0.0, 0.0, 0.0, 1.0);
  mainImage(color, gl_FragCoord.xy);
  wavelitFragColor = color;
}`;

  const FOOTER_IMAGE = `
void main() {
  vec4 color = vec4(0.0, 0.0, 0.0, 1.0);
  mainImage(color, gl_FragCoord.xy + wavelitOffset);
  wavelitFragColor = vec4(color.rgb, 1.0);
}`;

  // Transparent overlays (image effects) keep their alpha; output is premultiplied.
  const FOOTER_OVERLAY = `
void main() {
  vec4 color = vec4(0.0);
  mainImage(color, gl_FragCoord.xy + wavelitOffset);
  wavelitFragColor = clamp(color, 0.0, 1.0);
}`;

  const HEADER_LINES = HEADER.split('\n').length - 1;

  // Building blocks for Studio shaders (round 14; ShaderBlocks.Names in Wavelit.Core must list the same names).
  // A shader gets only the blocks it calls (and what they need), and never one it defines itself.
  const WL_LIB = [
    { name: 'wlHash', needs: [], code: 'float wlHash(vec2 p) { vec3 q = fract(vec3(p.xyx) * 0.1031); q += dot(q, q.yzx + 33.33); return fract((q.x + q.y) * q.z); }' },
    { name: 'wlHash2', needs: [], code: 'vec2 wlHash2(vec2 p) { vec3 q = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973)); q += dot(q, q.yzx + 33.33); return fract((q.xx + q.yz) * q.zy); }' },
    { name: 'wlNoise', needs: ['wlHash'], code: 'float wlNoise(vec2 p) { vec2 i = floor(p), f = fract(p); vec2 u = f * f * (3.0 - 2.0 * f); return mix(mix(wlHash(i), wlHash(i + vec2(1.0, 0.0)), u.x), mix(wlHash(i + vec2(0.0, 1.0)), wlHash(i + vec2(1.0, 1.0)), u.x), u.y); }' },
    { name: 'wlFbm', needs: ['wlNoise'], code: 'float wlFbm(vec2 p, int octaves) { float v = 0.0, a = 0.5, n = 0.0; mat2 r = mat2(0.8, 0.6, -0.6, 0.8); for (int i = 0; i < 6; i++) { if (i >= octaves) break; v += a * wlNoise(p); n += a; p = r * p * 2.03 + 17.0; a *= 0.5; } return n > 0.0 ? v / n : 0.0; }' },
    { name: 'wlPalette', needs: [], code: 'vec3 wlPalette(float t, vec3 a, vec3 b, vec3 c, vec3 d) { return a + b * cos(6.28318 * (c * t + d)); }' },
    { name: 'wlTonemap', needs: [], code: 'vec3 wlTonemap(vec3 col) { return 1.0 - exp(-max(col, vec3(0.0)) * 1.4); }' },
    { name: 'wlGrain', needs: ['wlHash'], code: 'vec3 wlGrain(vec3 col, vec2 fragCoord) { return col + (wlHash(fragCoord + fract(iTime * 0.37) * 113.0) - 0.5) * (2.0 / 255.0); }' },
    { name: 'wlGlow', needs: [], code: 'float wlGlow(float d, float r) { r = max(r, 1e-4); return 1.0 - smoothstep(r * 0.25, r, d) + 0.3 * exp(-d * d / (r * r * 10.0)); }' },
    { name: 'wlStars', needs: ['wlHash', 'wlHash2'], code: 'float wlStars(vec2 p, float density) { vec2 g = p * max(density, 1.0); vec2 id = floor(g); vec2 f = fract(g) - 0.5; float h = wlHash(id); vec2 o = (wlHash2(id) - 0.5) * 0.7; float d = length(f - o); float tw = 0.6 + 0.4 * sin(iTime * (0.5 + 1.8 * h) + h * 40.0); return step(h, 0.22) * (1.0 - smoothstep(0.0, 0.09, d)) * tw * (0.35 + 2.6 * h); }' },
    { name: 'wlSpace', needs: [], code: 'vec2 wlSpace(vec2 fragCoord) { return (fragCoord - iFocus.xy) / max(iFocus.z, 1.0); }' },
    { name: 'wlRot', needs: [], code: 'mat2 wlRot(float a) { float c = cos(a), s = sin(a); return mat2(c, -s, s, c); }' },
  ];
  const WL_BY_NAME = new Map(WL_LIB.map(b => [b.name, b]));

  // The blocks `code` calls but doesn't define, with what they need, in dependency order.
  function wlBlocks(code) {
    const src = String(code || '');
    const defines = (name) => new RegExp('\\b(?:float|vec2|vec3|vec4|mat2|int)\\s+' + name + '\\s*\\(').test(src);
    const picked = new Set();
    const visit = (name) => {
      if (picked.has(name)) return;
      const b = WL_BY_NAME.get(name);
      for (const dep of b.needs) visit(dep);
      picked.add(name);
    };
    for (const b of WL_LIB) if (new RegExp('\\b' + b.name + '\\s*\\(').test(src) && !defines(b.name)) visit(b.name);
    // A shader that defines a helper the picked blocks rely on would clash; such shaders get no blocks.
    for (const name of picked) if (defines(name)) return '';
    return [...picked].map(n => WL_BY_NAME.get(n).code).join('\n');
  }

  // Adaptive guard (plan §21.7): when frames keep arriving late, render at a lower resolution, then recover.
  // One step per 5 s window with more than 20% late frames; one step back after 60 s without trouble.
  const GUARD_STEPS = [1, 0.75, 0.5];
  const GUARD_WINDOW_MS = 5000, GUARD_RECOVER_MS = 60000, GUARD_LATE = 0.2;
  // Must agree with AudioSettings.CodeUsesAudio in Wavelit.Core and AUDIO in studio.js.
  const AUDIO_UNIFORMS = /\b(iAudio|iBeat|iSpectrum|iPeaks|iCentroid|iAudioPresence|wavelitMusic|ilMusic|ilBeat|ilAudio)\b/;

  // Tunables: an optional "// @params name min max default | …" line (up to 4) declares iParams.x..w.
  // program.params (values chosen with the Studio sliders) override the defaults.
  function parseParams(code) {
    const m = /^[ \t]*\/\/[ \t]*@params[ \t]+(.+)$/m.exec(code || '');
    if (!m) return [];
    return m[1].split('|').slice(0, 4).map(part => {
      const [name, lo, hi, def] = part.trim().split(/\s+/);
      const min = Number(lo), max = Number(hi), value = Number(def);
      if (!/^[A-Za-z][\w-]{0,23}$/.test(name || '') || ![min, max, value].every(Number.isFinite) || !(max > min)) return null;
      return { name, min, max, value: Math.min(max, Math.max(min, value)) };
    }).filter(Boolean);
  }

  function defaultParams(program) {
    const image = (program.passes || []).find(p => p.type === 'image');
    const declared = parseParams(image && image.code);
    const chosen = Array.isArray(program.params) ? program.params : [];
    const out = [0, 0, 0, 0];
    declared.forEach((d, i) => {
      const v = Number(chosen[i]);
      out[i] = Number.isFinite(v) ? Math.min(d.max, Math.max(d.min, v)) : d.value;
    });
    return out;
  }

  // Every live runtime, for the --frame-stats diagnostic.
  const live = new Set();

  // One frame clock for the whole page. Every layer (wallpaper, overlay, living-still effects, widget motion) counts
  // the same display refreshes, so layers that render every N-th refresh all render on the same ones: the page then
  // presents one frame per rendered frame. Separate counters drifted out of step (an overlay rebuilt while the
  // wallpaper ran rendered on the other refreshes), and the page presented on nearly every refresh.
  //
  // Smart frame rate: while nothing on the page is interacting (cursor away, music not driving any layer, widgets at
  // rest) and every running layer is a calm scene (program.calm: measured to change little between frames), the page
  // renders on every 2nd refresh at least. It goes back to full rate on the first refresh of any interaction, and
  // waits CALM_AFTER_MS of quiet before calming down again.
  const CALM_AFTER_MS = 1500;
  const clock = {
    tick: 0,
    vsync: 0,            // measured display refresh interval (ms)
    stamp: -1,           // the rAF timestamp of the current tick
    calm: false,
    quietSince: 0,
    awakeUntil: 0,
    /** Counts one refresh per rAF timestamp, however many loops call it in that frame. */
    advance(now) {
      if (now === this.stamp) return;
      if (this.stamp > 0) {
        const d = now - this.stamp;
        if (d > 2 && (!this.vsync || d < this.vsync * 1.6)) this.vsync = this.vsync ? this.vsync * 0.95 + d * 0.05 : d;
      }
      this.stamp = now;
      this.tick++;
      let quiet = now >= this.awakeUntil, any = false;
      if (quiet) {
        for (const r of live) {
          if (!r.running) continue;
          any = true;
          if (!r.isCalm()) { quiet = false; break; }
        }
      }
      if (!quiet || !any) { this.calm = false; this.quietSince = 0; return; }
      if (!this.quietSince) this.quietSince = now;
      this.calm = now - this.quietSince >= CALM_AFTER_MS;
    },
    /** How many refreshes apart frames at `fps` are (in calm mode at least 2). */
    divisor(fps) {
      const n = Math.max(1, Math.round(1000 / fps / (this.vsync || 1000 / 60)));
      return this.calm ? Math.max(2, n) : n;
    },
    /** For loops outside the shader runtimes: true on the refreshes a layer at `fps` should draw. */
    due(now, fps) {
      this.advance(now);
      return this.tick % this.divisor(fps) === 0;
    },
    /** Something is moving on the page (widget motion): stay at full rate for a moment. */
    wake(now, ms) {
      this.awakeUntil = Math.max(this.awakeUntil, now + ms);
      this.calm = false;
      this.quietSince = 0;
    },
  };

  // Constant uniform values, shared so the render loop allocates nothing per frame.
  const ONES = new Float32Array([1, 1, 1, 1]);
  const NO_CLICK = new Float32Array([0, 0, 1e4, 0]);
  const REAL_TIME = new Float32Array([0, 1, 0, 0]);

  class ShaderRuntime {
    constructor(canvas, program, getOptions, getPixelSize, getView, getTime) {
      this.canvas = canvas;
      this.program = program;
      this.getOptions = getOptions;
      this.getPixelSize = getPixelSize;
      this.getView = getView;
      this.getTime = getTime;
      this.raf = 0;
      this.running = false;
      this.lastFrame = 0;
      this.time = 0;
      this.frameIndex = 0;
      this.fpsEstimate = 30;
      this.disposed = false;
      this.onFrame = (t) => this.frame(t);
      this.rendered = [];     // timestamps of recent rendered frames (frame stats)
      this.guard = { level: 0, late: 0, total: 0, windowStart: 0, cleanSince: 0, lastRendered: 0 };
      // Scratch buffers reused every frame (no garbage at 60-144 fps per window and layer).
      this.chRes = new Float32Array(12);
      this.chTime = new Float32Array(4);
      this.date = new Float32Array(4);
      live.add(this);

      const overlay = !!program.overlay;
      const gl = canvas.getContext('webgl2', {
        alpha: overlay, antialias: false, depth: false, stencil: false,
        premultipliedAlpha: overlay, preserveDrawingBuffer: false, powerPreference: 'default',
      });
      if (!gl) throw new Error('WebGL 2 is not available on this PC (check your graphics drivers).');
      this.gl = gl;

      // A GPU reset (driver update, TDR, some resumes) loses the context: halt the loop but remember whether it should
      // run, so it picks up again once the context is restored (stop() would forget that).
      this.onLost = (e) => { e.preventDefault(); this.halt(); };
      this.onRestored = () => {
        if (this.disposed) return;
        try { this.build(); } catch (err) { console.warn('Wavelit: rebuild after GPU reset failed', err); return; }
        if (this.wantRunning) this.start();
      };
      canvas.addEventListener('webglcontextlost', this.onLost);
      canvas.addEventListener('webglcontextrestored', this.onRestored);

      try {
        this.build();
      } catch (err) {
        this.dispose();   // a shader that doesn't compile releases its GPU context right away
        throw err;
      }
    }

    build() {
      const gl = this.gl;
      this.halfFloat = !!gl.getExtension('EXT_color_buffer_float');
      gl.getExtension('OES_texture_float_linear');

      this.vao = gl.createVertexArray();
      gl.bindVertexArray(this.vao);
      this.vbo = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, this.vbo);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
      gl.enableVertexAttribArray(0);
      gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);

      this.black = this.solidTexture();
      this.keyboard = this.keyboardTexture();
      this.textures = new Map();   // url -> { tex, w, h }
      this.samplers = new Map();   // "filter|wrap" -> WebGLSampler
      this.targets = new Map();    // buffer output id -> ping-pong target

      const passes = this.program.passes || [];
      const common = passes.filter(p => p.type === 'common').map(p => p.code).join('\n');
      const vs = this.compile(gl.VERTEX_SHADER, VERTEX, 'vertex', 0);

      this.passes = passes
        .filter(p => p.type === 'buffer' || p.type === 'image')
        .map(p => {
          const footer = p.type !== 'image' ? FOOTER_BUFFER : this.program.overlay ? FOOTER_OVERLAY : FOOTER_IMAGE;
          const lib = wlBlocks(common + '\n' + p.code);
          const source = HEADER + (lib ? lib + '\n' : '') + (common ? common + '\n' : '') + p.code + footer;
          const fs = this.compile(gl.FRAGMENT_SHADER, source, p.type === 'image' ? 'Image' : 'Buffer',
            HEADER_LINES + (lib ? lib.split('\n').length : 0) + (common ? common.split('\n').length : 0));
          const prog = gl.createProgram();
          gl.attachShader(prog, vs);
          gl.attachShader(prog, fs);
          gl.bindAttribLocation(prog, 0, 'wavelitPos');
          gl.linkProgram(prog);
          gl.deleteShader(fs);
          if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) {
            const log = gl.getProgramInfoLog(prog);
            gl.deleteProgram(prog);
            throw new Error('Shader failed to link: ' + log);
          }
          const u = (n) => gl.getUniformLocation(prog, n);
          return {
            type: p.type,
            outputId: p.outputId,
            inputs: (p.inputs || []).filter(i => i.channel >= 0 && i.channel < 4),
            prog,
            loc: {
              res: u('iResolution'), time: u('iTime'), delta: u('iTimeDelta'), rate: u('iFrameRate'),
              frame: u('iFrame'), chTime: u('iChannelTime'), chRes: u('iChannelResolution'),
              mouse: u('iMouse'), date: u('iDate'), sampleRate: u('iSampleRate'),
              ch: [u('iChannel0'), u('iChannel1'), u('iChannel2'), u('iChannel3')],
              focus: u('iFocus'), viewport: u('iViewport'), offset: u('wavelitOffset'),
              pointer: u('iPointer'), click: u('iClick'), trail: u('iTrail'), tint: u('wavelitTint'), style: u('wavelitStyle'),
              audio: u('iAudio'), beat: u('iBeat'), spectrum: u('iSpectrum'), peaks: u('iPeaks'),
              centroid: u('iCentroid'), presence: u('iAudioPresence'), music: u('wavelitMusic'), params: u('iParams'),
            },
            usesPointer: /\b(iMouse|iPointer|iClick|iTrail)\b/.test(p.code + common),
            usesAudio: AUDIO_UNIFORMS.test(p.code + common),
          };
        });
      gl.deleteShader(vs);

      if (!this.passes.some(p => p.type === 'image')) throw new Error('Shader has no image pass.');
      this.usesPointer = this.passes.some(p => p.usesPointer);
      this.usesAudio = this.passes.some(p => p.usesAudio);
      this.params = defaultParams(this.program);

      for (const pass of this.passes) {
        for (const input of pass.inputs) {
          if (input.kind === 'texture' && input.url && !this.textures.has(input.url)) this.loadTexture(input);
        }
      }

      this.resize();
    }

    compile(type, source, label, lineOffset) {
      const gl = this.gl;
      const shader = gl.createShader(type);
      gl.shaderSource(shader, source);
      gl.compileShader(shader);
      if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS) && !gl.isContextLost()) {
        const log = (gl.getShaderInfoLog(shader) || '')
          .replace(/ERROR: 0:(\d+)/g, (_, n) => `line ${Math.max(1, Number(n) - lineOffset)}`)
          .split('\n').filter(Boolean).slice(0, 4).join(' | ');
        gl.deleteShader(shader);
        throw new Error(`${label} shader failed to compile: ${log}`);
      }
      return shader;
    }

    solidTexture() {
      const gl = this.gl;
      const tex = gl.createTexture();
      gl.bindTexture(gl.TEXTURE_2D, tex);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([0, 0, 0, 255]));
      return tex;
    }

    // Shadertoy keyboard texture: 256×3, all keys released (wallpapers get no keyboard input).
    keyboardTexture() {
      const gl = this.gl;
      const tex = gl.createTexture();
      gl.bindTexture(gl.TEXTURE_2D, tex);
      gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, 256, 3, 0, gl.RED, gl.UNSIGNED_BYTE, new Uint8Array(256 * 3));
      gl.pixelStorei(gl.UNPACK_ALIGNMENT, 4);
      return tex;
    }

    loadTexture(input) {
      const gl = this.gl;
      const entry = { tex: this.solidTexture(), w: 1, h: 1 };
      this.textures.set(input.url, entry);
      const img = new Image();
      img.crossOrigin = 'anonymous';
      img.onload = () => {
        if (this.disposed || gl.isContextLost()) return;
        gl.bindTexture(gl.TEXTURE_2D, entry.tex);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, !!input.vFlip);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, img);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
        gl.generateMipmap(gl.TEXTURE_2D);
        entry.w = img.naturalWidth;
        entry.h = img.naturalHeight;
      };
      img.src = input.url;
    }

    sampler(filter, wrap, allowMipmap) {
      const key = `${filter}|${wrap}|${allowMipmap}`;
      let s = this.samplers.get(key);
      if (s) return s;
      const gl = this.gl;
      s = gl.createSampler();
      const mag = filter === 'nearest' ? gl.NEAREST : gl.LINEAR;
      const min = filter === 'nearest' ? gl.NEAREST
        : filter === 'mipmap' && allowMipmap ? gl.LINEAR_MIPMAP_LINEAR : gl.LINEAR;
      const w = wrap === 'repeat' ? gl.REPEAT : gl.CLAMP_TO_EDGE;
      gl.samplerParameteri(s, gl.TEXTURE_MAG_FILTER, mag);
      gl.samplerParameteri(s, gl.TEXTURE_MIN_FILTER, min);
      gl.samplerParameteri(s, gl.TEXTURE_WRAP_S, w);
      gl.samplerParameteri(s, gl.TEXTURE_WRAP_T, w);
      this.samplers.set(key, s);
      return s;
    }

    resize() {
      const opts = this.getOptions();
      const px = this.getPixelSize();
      // program.maxScale: a Studio shader that only fits the budget at a lower resolution stays there (round 14).
      const cap = Number(this.program.maxScale) > 0 ? Math.min(1, Math.max(0.5, Number(this.program.maxScale))) : 1;
      const scale = Math.min(1, Math.max(0.25, Math.min(opts.scale || 1, cap) * GUARD_STEPS[this.guard ? this.guard.level : 0]));
      const w = Math.max(1, Math.round(px.width * scale));
      const h = Math.max(1, Math.round(px.height * scale));
      if (this.canvas.width === w && this.canvas.height === h && this.targets.size === this.bufferCount()) return;
      this.canvas.width = w;
      this.canvas.height = h;
      this.recreateTargets(w, h);
      this.frameIndex = 0;
    }

    bufferCount() {
      return this.passes ? this.passes.filter(p => p.type === 'buffer' && p.outputId).length : 0;
    }

    recreateTargets(w, h) {
      const gl = this.gl;
      for (const t of this.targets.values()) this.deleteTarget(t);
      this.targets.clear();
      for (const pass of this.passes) {
        if (pass.type !== 'buffer' || !pass.outputId) continue;
        const make = () => {
          const tex = gl.createTexture();
          gl.bindTexture(gl.TEXTURE_2D, tex);
          if (this.halfFloat) gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA16F, w, h, 0, gl.RGBA, gl.HALF_FLOAT, null);
          else gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, w, h, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
          gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
          gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
          const fbo = gl.createFramebuffer();
          gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
          gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
          gl.clearColor(0, 0, 0, 0);
          gl.clear(gl.COLOR_BUFFER_BIT);
          return { tex, fbo };
        };
        this.targets.set(String(pass.outputId), { read: make(), write: make(), w, h });
      }
      gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    }

    deleteTarget(t) {
      const gl = this.gl;
      for (const side of [t.read, t.write]) {
        gl.deleteFramebuffer(side.fbo);
        gl.deleteTexture(side.tex);
      }
    }

    start() {
      this.wantRunning = true;
      if (this.running || this.disposed) return;
      this.running = true;
      this.lastFrame = 0;
      this.guard.lastRendered = 0;   // a pause is not a late frame
      this.raf = requestAnimationFrame(this.onFrame);
    }

    stop() {
      this.wantRunning = false;
      this.halt();
    }

    /** Cancels the frame loop without changing whether it should run (context loss). */
    halt() {
      this.running = false;
      if (this.raf) cancelAnimationFrame(this.raf);
      this.raf = 0;
    }

    /** True while this layer could run at the calm rate (see clock). */
    isCalm() {
      if (!this.program.calm) return false;
      if (this.usesPointer && window.WavelitPointer && window.WavelitPointer.isActive()) return false;
      if (this.usesAudio && this.program.music !== false && window.WavelitAudio && window.WavelitAudio.sample().presence > 0.02) return false;
      return true;
    }

    frame(now) {
      if (!this.running) return;
      this.raf = requestAnimationFrame(this.onFrame);
      clock.advance(now);
      const opts = this.getOptions();
      // A cursor-reactive shader follows the cursor at 60 fps while it's on the desktop, then drops back.
      const lively = this.usesPointer && window.WavelitPointer && window.WavelitPointer.isActive();
      const fps = Math.max(10, lively ? Math.max(60, opts.fps || 30) : opts.fps || 30);
      // Even pacing: render on every N-th display refresh, N = refresh / target, counted on the page's shared clock.
      // A time threshold would land on an uneven mix of refreshes (at 143 Hz, "60 fps" became ~48 fps with judder).
      const divisor = clock.divisor(fps);
      if (clock.tick % divisor !== 0) return;
      this.watch(now, divisor * (clock.vsync || 1000 / 60));
      this.rendered.push(now);
      if (this.rendered.length > 600) this.rendered.splice(0, this.rendered.length - 600);
      // iTime follows the page's wallpaper timeline (shared between Extend slices).
      const time = this.getTime();
      const dt = this.lastFrame ? Math.min(Math.max(time - this.time, 0), 0.1) : 1 / fps;
      this.lastFrame = now;
      this.time = time;
      this.fpsEstimate = this.fpsEstimate * 0.9 + (1 / Math.max(dt, 1e-3)) * 0.1;
      if (!this.gl.isContextLost()) this.render(dt);
    }

    watch(now, expected) {
      const g = this.guard;
      if (g.lastRendered) {
        const interval = now - g.lastRendered;
        if (interval < 1000) {   // longer gaps are the page being hidden or paused, not slowness
          g.total++;
          if (interval > expected * 1.6) g.late++;
        }
      }
      g.lastRendered = now;
      if (!g.windowStart) { g.windowStart = now; g.cleanSince = now; }
      if (now - g.windowStart < GUARD_WINDOW_MS) return;
      const struggling = g.total >= 20 && g.late / g.total > GUARD_LATE;
      let changed = false;
      if (struggling) {
        g.cleanSince = now;
        if (g.level < GUARD_STEPS.length - 1) { g.level++; changed = true; }
      } else if (g.level > 0 && now - g.cleanSince >= GUARD_RECOVER_MS) {
        g.level--;
        g.cleanSince = now;
        changed = true;
      }
      g.windowStart = now;
      g.late = 0;
      g.total = 0;
      if (changed) this.resize();
    }

    // Maps the canvas (physical px, top-left origin) to fragCoord space (render-scaled, bottom-left origin).
    canvasSpace() {
      const v = this.getView();
      const k = this.canvas.width / Math.max(1, v.viewport.width);
      const ch = v.canvas.height;
      return {
        k,
        canvasHeight: ch,
        res: [v.canvas.width * k, ch * k],
        offset: [v.viewport.x * k, (ch - v.viewport.y - v.viewport.height) * k],
        focus: [v.focus.x * k, (ch - v.focus.y) * k, v.focus.size * k],
      };
    }

    render(dt) {
      const gl = this.gl;
      const space = this.canvasSpace();
      const d = new Date();
      const date = this.date;
      date[0] = d.getFullYear(); date[1] = d.getMonth(); date[2] = d.getDate();
      date[3] = d.getHours() * 3600 + d.getMinutes() * 60 + d.getSeconds() + d.getMilliseconds() / 1000;
      this.chTime.fill(this.time);
      const ptr = this.usesPointer && window.WavelitPointer ? window.WavelitPointer.sample(space.k, space.canvasHeight) : null;
      const tint = this.program.tint ? this.program.tint() : null;
      // program.music === false: an overlay whose "Move with the music" is off keeps real time (no clock jump).
      const snd = this.usesAudio && this.program.music !== false && window.WavelitAudio ? window.WavelitAudio.sample() : null;
      const style = this.program.style ? this.program.style() : null;

      for (const pass of this.passes) {
        const target = pass.type === 'buffer' ? this.targets.get(String(pass.outputId)) : null;
        const w = target ? target.w : this.canvas.width;
        const h = target ? target.h : this.canvas.height;
        gl.bindFramebuffer(gl.FRAMEBUFFER, target ? target.write.fbo : null);
        gl.viewport(0, 0, w, h);
        gl.useProgram(pass.prog);

        const chRes = this.chRes;
        chRes.fill(0);
        for (let ch = 0; ch < 4; ch++) {
          gl.activeTexture(gl.TEXTURE0 + ch);
          gl.bindTexture(gl.TEXTURE_2D, this.black);
          gl.bindSampler(ch, null);
        }
        for (const input of pass.inputs) {
          const ch = input.channel;
          let tex = this.black, iw = 1, ih = 1, mip = false;
          if (input.kind === 'buffer') {
            const src = this.targets.get(String(input.bufferId));
            if (src) { tex = src.read.tex; iw = src.w; ih = src.h; }
          } else if (input.kind === 'texture') {
            const t = this.textures.get(input.url);
            if (t) { tex = t.tex; iw = t.w; ih = t.h; mip = true; }
          } else if (input.kind === 'keyboard') {
            tex = this.keyboard; iw = 256; ih = 3;
          }
          gl.activeTexture(gl.TEXTURE0 + ch);
          gl.bindTexture(gl.TEXTURE_2D, tex);
          gl.bindSampler(ch, this.sampler(input.kind === 'keyboard' ? 'nearest' : input.filter, input.wrap, mip));
          chRes[ch * 3] = iw; chRes[ch * 3 + 1] = ih; chRes[ch * 3 + 2] = 1;
        }

        const L = pass.loc;
        // Buffers stay window-sized (only single-window shaders use them); the image pass sees the canvas.
        const image = !target;
        const res = image ? space.res : [w, h];
        const offset = image ? space.offset : [0, 0];
        if (L.res) gl.uniform3f(L.res, res[0], res[1], 1);
        if (L.offset) gl.uniform2f(L.offset, offset[0], offset[1]);
        if (L.viewport) gl.uniform4f(L.viewport, offset[0], offset[1], w, h);
        if (L.focus) gl.uniform3f(L.focus, space.focus[0], space.focus[1], space.focus[2]);
        if (L.time) gl.uniform1f(L.time, this.time);
        if (L.delta) gl.uniform1f(L.delta, dt);
        if (L.rate) gl.uniform1f(L.rate, this.fpsEstimate);
        if (L.frame) gl.uniform1i(L.frame, this.frameIndex);
        if (L.chTime) gl.uniform1fv(L.chTime, this.chTime);
        if (L.chRes) gl.uniform3fv(L.chRes, chRes);
        // Buffers work in window pixels, the image pass in canvas pixels; the cursor follows suit.
        const shift = image ? [0, 0] : offset;
        if (L.mouse) {
          if (ptr) gl.uniform4f(L.mouse, ptr.mouse[0] - shift[0], ptr.mouse[1] - shift[1],
            ptr.mouse[2] - Math.sign(ptr.mouse[2]) * shift[0], ptr.mouse[3] - Math.sign(ptr.mouse[3]) * shift[1]);
          else gl.uniform4f(L.mouse, 0, 0, 0, 0);
        }
        if (L.pointer) {
          if (ptr) gl.uniform4f(L.pointer, ptr.pointer[0] - shift[0], ptr.pointer[1] - shift[1], ptr.pointer[2], ptr.pointer[3]);
          else gl.uniform4f(L.pointer, 0, 0, 0, 0);
        }
        if (L.click) gl.uniform4fv(L.click, ptr ? ptr.click : NO_CLICK);
        if (L.trail && ptr) gl.uniform4fv(L.trail, ptr.trail);
        if (L.tint) gl.uniform4fv(L.tint, tint || ONES);
        if (L.style) gl.uniform4fv(L.style, style || ONES);
        if (L.date) gl.uniform4fv(L.date, date);
        if (snd) {
          if (L.audio) gl.uniform4fv(L.audio, snd.audio);
          if (L.beat) gl.uniform4fv(L.beat, snd.beat);
          if (L.spectrum) gl.uniform4fv(L.spectrum, snd.spectrum);
          if (L.peaks) gl.uniform4fv(L.peaks, snd.peaks);
          if (L.centroid) gl.uniform1f(L.centroid, snd.centroid);
          if (L.presence) gl.uniform1f(L.presence, snd.presence);
          if (L.music) gl.uniform4fv(L.music, snd.music || REAL_TIME);
        } else {
          if (L.beat) gl.uniform4f(L.beat, 0, 1e4, 0, 0);
          if (L.music) gl.uniform4f(L.music, 0, 1, 0, 0);
        }
        if (L.params) gl.uniform4fv(L.params, this.params);
        if (L.sampleRate) gl.uniform1f(L.sampleRate, 44100);
        for (let ch = 0; ch < 4; ch++) if (L.ch[ch]) gl.uniform1i(L.ch[ch], ch);

        gl.drawArrays(gl.TRIANGLES, 0, 3);

        if (target) {
          const tmp = target.read;
          target.read = target.write;
          target.write = tmp;
        }
      }
      this.frameIndex++;
    }

    /** Frame pacing over the last ~600 rendered frames: rate, mean interval and p95 jitter (ms). */
    frameStats() {
      const t = this.rendered;
      if (t.length < 20) return null;
      const iv = [];
      for (let i = 1; i < t.length; i++) iv.push(t[i] - t[i - 1]);
      const sorted = iv.slice().sort((a, b) => a - b);
      const median = sorted[sorted.length >> 1];
      const dev = iv.map(v => Math.abs(v - median)).sort((a, b) => a - b);
      const mean = iv.reduce((a, b) => a + b, 0) / iv.length;
      return {
        name: this.program.name || 'shader',
        fps: Math.round(10000 / mean) / 10,
        meanMs: Math.round(mean * 100) / 100,
        p95JitterMs: Math.round(dev[Math.floor(dev.length * 0.95)] * 100) / 100,
        refreshHz: clock.vsync ? Math.round(10000 / clock.vsync) / 10 : null,
        calm: clock.calm,
        frames: t.length,
        resolution: GUARD_STEPS[this.guard.level],   // < 1 while the adaptive guard has eased resolution down
      };
    }

    dispose() {
      this.disposed = true;
      live.delete(this);
      this.stop();
      const gl = this.gl;
      this.canvas.removeEventListener('webglcontextlost', this.onLost);
      this.canvas.removeEventListener('webglcontextrestored', this.onRestored);
      if (!gl.isContextLost()) {
        // Any of these may be missing when a build failed part-way.
        if (this.targets) for (const t of this.targets.values()) this.deleteTarget(t);
        if (this.textures) for (const t of this.textures.values()) gl.deleteTexture(t.tex);
        if (this.samplers) for (const s of this.samplers.values()) gl.deleteSampler(s);
        for (const p of this.passes || []) gl.deleteProgram(p.prog);
        if (this.black) gl.deleteTexture(this.black);
        if (this.keyboard) gl.deleteTexture(this.keyboard);
        if (this.vbo) gl.deleteBuffer(this.vbo);
        if (this.vao) gl.deleteVertexArray(this.vao);
      }
      // Release the GPU context immediately instead of waiting for garbage collection.
      const lose = gl.getExtension('WEBGL_lose_context');
      if (lose) lose.loseContext();
    }
  }

  /** Sets the slider values live (Studio tunables) without rebuilding. */
  ShaderRuntime.prototype.setParams = function (values) {
    this.program = Object.assign({}, this.program, { params: values });
    this.params = defaultParams(this.program);
  };

  window.WavelitShaderRuntime = ShaderRuntime;
  window.WavelitShaderParams = parseParams;
  window.WavelitFrameClock = clock;
  window.WavelitFrameStats = () => Array.from(live).map(r => r.frameStats()).filter(Boolean);
})();
