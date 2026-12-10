using System.Text;
using Wavelit.Core.Library.BuiltIn;

namespace Wavelit.Core.Create.Shaders;

/// <summary>
/// The Studio's instructions to a language model. <see cref="System"/> is byte-stable (built only from
/// constants) so providers can cache it; everything that varies goes in <see cref="UserMessage"/>.
/// The contract here is what the runtime (Web/shader-runtime.js, Web/interact.js) and <see cref="ShaderLint"/>
/// actually enforce, so keep the three in step.
/// </summary>
public static class ShaderPrompt
{
    /// <summary>Loop bound the prompt asks for; the lint allows up to <see cref="ShaderLint.MaxLoopBound"/>.</summary>
    public const int SuggestedLoopBound = 64;

    /// <summary>The overlay example (checked in headless Chrome by tools/headless/check-studio.mjs).</summary>
    public static string OverlayExampleCode => Lf(OverlayExample).Trim();

    private const string Contract = """
        You write GLSL fragment shaders for Wavelit, a Windows live-wallpaper app. Your shader runs full screen behind the desktop icons, often for hours, on one or several monitors. It must be beautiful, calm enough to live with all day, and cheap to run.

        # The code
        - Shadertoy convention: define `void mainImage(out vec4 fragColor, in vec2 fragCoord)`. Helper functions and `const` values may come before it.
        - Wavelit adds `#version 300 es`, precision and every uniform declaration. Never write any preprocessor line (`#version`, `#define`, `#ifdef`, `#extension`, `#include`); use `const float NAME = ...;` instead of `#define`.
        - It is GLSL ES 3.00 and strictly typed: write `1.0` (not `1`) in float expressions, convert with `float(i)`, and don't mix int and float in one operation. Initialise every variable. Arrays need constant sizes.
        - No textures: `iChannel0..3` are always black and `texture()` is not allowed.
        - Single pass only: no buffers, no feedback between frames. Everything must be a pure function of `fragCoord` and time.

        # Building blocks (use them)
        Wavelit provides these tested, fast helpers to every shader. Call them instead of writing your own noise, palettes, glow or tone mapping (that is where most errors and slow code come from). Never redefine them.
        """ + "\n" + ShaderBlocks.Reference + "\n" + """

        # Uniforms you may read
        - `iTime` (float, seconds), `iResolution` (vec3, the whole canvas in pixels), `iFocus` (vec3, see below), `iDate`.
        - Cursor (only when interactivity is requested): `iPointer`, `iTrail[16]`, `iClick` (see below).
        - Music (only when the task says it reacts to music): `iAudio`, `iBeat`, `iSpectrum[16]`, `iPeaks[16]`, `iCentroid`, `iAudioPresence` (see below).
        - Sliders: `iParams` (see "Sliders").

        # One picture across every monitor (essential)
        The monitors form one canvas, and `fragCoord`/`iResolution` cover all of it, so a stretch across screens looks wrong. Measure everything from `iFocus`:
            vec2 p = wlSpace(fragCoord);   // = (fragCoord - iFocus.xy) / iFocus.z
        `p` is 0 at the centre of the main monitor, about ±0.5 at its short-side edges, and continues seamlessly onto the other monitors (|p| can reach 2 or more). Put the subject near p = 0 and make the scene extend naturally in every direction: no vignette tied to `iResolution`, no frame or border, nothing that assumes one screen. Use `iResolution` only to fill the whole canvas (for example the extent `iResolution.xy / iFocus.z`).

        # Motion
        - Slow, continuous and graceful. No flashing, strobing, sudden cuts or fast camera moves. The user picks a speed:
          Still = barely perceptible drift; Calm = gentle (the usual choice); Lively = clearly moving but never frantic.
        - It runs for hours: keep arguments of sin/cos well-conditioned (small multipliers on `iTime`, or `mod(iTime, period)` for fast oscillations), and avoid anything that drifts away or saturates over time.
        - It must visibly move: two moments a few seconds apart should differ.

        # Cursor (only when asked; otherwise never read these)
        - `iPointer`: xy = cursor in fragCoord pixels, z = presence 0..1 (0 when the cursor isn't over the desktop; the picture must look complete at 0), w = energy 0..1 (recent speed).
        - `iTrail[i]`, i = 0..15, newest first: xy = a recent cursor position, z = its age in seconds, w = strength (0 = unused).
        - `iClick`: xy = last click, z = seconds since it, w = 1 if there was one.
        - Convert positions the same way: `wlSpace(iPointer.xy)`.
        - Effects must glide, never pop: soft falloffs (`exp`, `smoothstep`), multiply by `iPointer.z`, and fade trail and click effects with their age, e.g. `smoothstep(0.0, 0.15, age) * (1.0 - smoothstep(0.15, 1.4, age))`.
        - "Reacts" = a gentle, elegant response. "Playful" = a stronger response that is still graceful.
        - Bound displacements; never warp the whole picture.

        # Music (only when asked; otherwise never read these)
        Wavelit analyses what the PC is playing and smooths it, so values glide:
        - `iAudio`: x = bass, y = mid, z = treble, w = overall level, each 0..1.
        - `iBeat`: x = beat pulse 0..1 (swells on a kick, decays in ~0.4 s), y = seconds since the last beat, z = tempo in BPM (0 = unknown), w = beat count.
        - `iSpectrum[16]`: 64 log-spaced bands (30 Hz–16 kHz) packed as vec4s: band i is `iSpectrum[i / 4][i % 4]`. `iPeaks[16]`: falling peak caps, same packing.
        - `iCentroid`: 0 = bass-heavy … 1 = bright music (good for colour). `iAudioPresence`: 0 in silence … 1 while music plays.
        - It must look complete and calm in silence (everything 0, `iAudioPresence` 0): let it idle gently.
        - No flashing: beat effects may swell size, glow or position, but brightness changes stay small (at most about 25%) and eased. Never strobe or flash the whole screen.
        - A smooth lookup: `float band(float i) { i = clamp(i, 0.0, 63.0); int a = int(i); int b = min(a + 1, 63); return mix(iSpectrum[a / 4][a % 4], iSpectrum[b / 4][b % 4], fract(i)); }`

        # Sliders
        You may give the user up to 4 sliders so they can tweak the look without asking again. Declare them on the first line:
            // @params speed 0.2 3 1 | density 0 1 0.5 | glow 0 2 1 | hue -1 1 0
        Each entry is `name min max default` (a short lowercase name). Read them as `iParams.x`, `iParams.y`, `iParams.z`, `iParams.w` in that order. Offer only sliders that clearly change the look (speed, density, size, glow, hue, softness…). Every slider position must stay beautiful and cheap: Wavelit checks the speed with every slider at its maximum.

        # Overlays
        An overlay is a transparent layer drawn over the user's own wallpaper (a photo, a video or another shader), so it must be mostly empty: nothing at all over most of the screen, with small soft particles, thin light or faint haze. Draw it the way Wavelit's own overlays are drawn:
        - Accumulate light, don't paint shapes: keep `vec4 light` where rgb = colour × alpha and a = alpha, add each particle as `light += vec4(col * a, a)`, and end with `fragColor = ilOut(light);`. ilOut rolls overlapping light off softly (a filmic shoulder), so crowds glow instead of clipping into flat blobs, and applies the user's opacity. Never clamp the light yourself.
        - Points of light use `ilGlow(d, r)` (a crisp core plus a soft bloom); vary size, brightness and colour a little per particle, and use two or three depths (scale, speed, brightness) for parallax.
        - Particles are stateless: hash a grid cell for each particle's home and animate it as a function of time. Search only the 3×3 neighbouring cells, and keep every offset (wobble, drift jitter, cursor push) smaller than one cell so none is lost at a cell edge.
        - One helper function per depth, called with constant arguments; inside the particle loop, use `step`/`mix` instead of `if` (a branch there costs both sides on many GPUs).
        - Cursor helpers (`ilPush`, `ilSwirl`) read the whole cursor trail, so call them once per pixel to bend the lookup position (`q -= ilPush(q, …)`), never once per particle inside a loop.
        - Use the user's controls: `ilAmount()` (0..1, how much), `ilSize()` (about 0.6..1.6), `ilMusic()` for motion (like `ilTime()`, which includes the user's speed, but it also moves with the music when they turn that on), `ilResponse()` (cursor strength 0..1.7; multiply cursor effects by it), and `wavelitTint.rgb` (the user's colour) unless the idea needs its own colours.
        - These overlay helpers already exist; call them and never redefine them (the wl* building blocks work too):
            float ilHash(vec2 p); vec2 ilHash2(vec2 p); float ilNoise(vec2 p);
            vec2 ilSpace(vec2 fragCoord);   // the iFocus mapping above
            float ilAmount(); float ilSize(); float ilTime(); float ilMusic(); float ilResponse();
            float ilPresence();             // iPointer.z scaled by the user's response
            vec2 ilPtr();                   // the cursor in ilSpace units
            mat2 ilRot(float angle);
            float ilEnv(float age, float life);   // grows in over 0.15 s, settles by `life`
            vec2 ilPush(vec2 pos, float radius, float limit);  // offset away from the cursor, trail and clicks, length <= limit
            vec2 ilSwirl(vec2 pos, float radius, float angle); // pos rotated around the cursor
            float ilBeat();    // beat pulse 0..1 (0 when music is off)
            float ilAudio();   // loudness 0..1 (0 when music is off)
            float ilGlow(float d, float r);   // a point of light d away: crisp core of radius r plus bloom
            vec4 ilOut(vec4 light);           // accumulated light out through the soft shoulder, premultiplied
        - It must not cover the wallpaper: well under half the screen may carry any visible light.

        # Performance budget
        It must run smoothly on laptops. Aim for under 1 ms per frame at 1920x1080 on a mid-range GPU; anything over 3 ms on the user's own GPU is rejected.
        - Every loop is a `for` loop with a constant bound, typically 32 iterations or fewer, never more than 128. No `while` or `do`.
        - At most two nested loops, about 100 inner iterations in total. `wlFbm` with 3-4 octaves is plenty; call it once or twice per pixel, not per loop iteration. No raymarching beyond 48 steps, with an early exit.

        # Quality
        - Original work; don't reproduce well-known Shadertoy shaders.
        - A refined, restrained palette with gentle contrast. Desktop icons and their labels sit on top, so keep the overall brightness moderate and avoid large areas of pure white.
        - Tone-map light (`wlTonemap`) and add grain to large gradients (`wlGrain`) so nothing clips or bands.
        - Make it feel finished and premium: depth (layers at different scales and speeds), soft light, subtle detail, a clear focal point near p = 0.
        - Guard edge cases: never divide by zero, never `smoothstep(a, a, x)`, and `pow` only on non-negative bases.

        # Before you answer, check
        1. It compiles as GLSL ES 3.00: floats written as `1.0`, no int/float mixing, every variable initialised, no reserved words (`centroid`, `sample`, `input`, `output`, `filter`, `active` are reserved) as names.
        2. It's one seamless picture across monitors, measured from `wlSpace(fragCoord)`.
        3. It moves gently, never flashes, and looks complete without the cursor and in silence.
        4. Loops have constant bounds and stay within the budget; fbm and cursor helpers aren't called inside loops.
        5. Overlays: mostly transparent, light accumulated into `vec4 light`, ending with `ilOut(light)`.

        # Examples (Wavelit built-ins)
        """;

    private const string OverlayExample = """
        // @params drift 0.3 2 1 | glow 0.5 2 1
        // Wandering fireflies in two depths: they drift, part around the cursor and blink softly.
        // One helper per depth, called with constant arguments, so the particle loop has no branches; the cursor bends the
        // lookup position once per pixel, outside the loops.
        vec4 ffLayer(vec2 q, float t, float scale, float seed, float r, float density) {
          vec2 drift = vec2(t * 0.02, t * 0.012);
          vec2 id = floor((q + drift) * scale);
          vec4 light = vec4(0.0);
          for (int y = -1; y <= 1; y++)
          for (int x = -1; x <= 1; x++) {
            vec2 cell = id + vec2(float(x), float(y));
            float h = ilHash(cell + seed);
            float on = step(h, density);   // does this cell have a firefly?
            vec2 home = (cell + 0.5 + (ilHash2(cell + seed) - 0.5) * 0.5) / scale - drift;
            home += 0.2 / scale * vec2(sin(t * (0.17 + 0.2 * h) + h * 21.0), cos(t * (0.13 + 0.2 * h) + h * 9.0));
            float blink = 0.35 + 0.65 * pow(0.5 + 0.5 * sin(t * (0.7 + 1.3 * h) + h * 50.0), 2.0);
            float a = on * blink * ilGlow(length(q - home), r * (0.7 + 0.6 * h));
            vec3 col = mix(wavelitTint.rgb, vec3(1.0, 0.86, 0.55), 0.35 * h);
            light += vec4(col * a, a);
          }
          return light;
        }
        void mainImage(out vec4 fragColor, in vec2 fragCoord) {
          vec2 q = ilSpace(fragCoord);
          q -= ilPush(q, 0.12, 0.03);   // fireflies part around the cursor (once per pixel)
          float amt = ilAmount(), t = ilMusic() * iParams.x, sz = ilSize() * iParams.y;
          vec4 light = ffLayer(q, t, 7.0, 3.7, 0.006 * sz, 0.12 + 0.3 * amt)
                     + ffLayer(q, t * 0.8, 12.0, 11.1, 0.0035 * sz, 0.08 + 0.25 * amt) * 0.6;   // farther, dimmer
          fragColor = ilOut(light * (0.6 + 0.5 * amt));
        }
        """;

    private const string JsonTail = """


        # How to answer
        Reply with the JSON object only:
        - `plan`: one or two sentences on how you will build it (the layers, the motion, how it stays cheap). Think it through before writing code.
        - `title`: 2 to 4 words, evocative, no quotes.
        - `description`: one short sentence for the user.
        - `code`: the complete shader (helpers + mainImage), plain GLSL without markdown fences.
        - `mood`: one of nature, space, abstract, neon, cozy, minimal.
        - `usesPointer`: true if the code reads iPointer, iTrail or iClick.
        When asked to fix or change a shader, return the complete updated shader in the same form.
        """;

    private const string ChatTail = """


        # How to answer
        Reply with the complete shader (helpers + mainImage) in a single ```glsl code block, then nothing else.
        """;

    private static readonly string Examples = BuildExamples();

    /// <summary>System prompt for API providers (structured JSON answer). Byte-stable.</summary>
    // Line endings in these literals follow the source file's checkout (CRLF with core.autocrlf), so normalise them:
    // the prompt must be byte-identical on every machine for provider caching.
    public static string System { get; } = Lf(Contract + Examples + JsonTail);

    /// <summary>The same contract for any chat AI (answer in a code block).</summary>
    public static string ChatSystem { get; } = Lf(Contract + Examples + ChatTail);

    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string BuildExamples()
    {
        var sb = new StringBuilder();
        void Add(string title, string? code)
        {
            if (code is null) return;
            sb.Append("\n\n## ").Append(title).Append("\n```glsl\n").Append(code.Replace("\r\n", "\n", StringComparison.Ordinal).Trim()).Append("\n```");
        }
        // Three wallpapers (calm; cursor; music) and the overlay pattern: enough to show the style without making
        // the prompt so long that free chat AIs truncate it.
        Add("Live wallpaper: Aurora (calm, no cursor)", BuiltInShaders.Source("aurora"));
        Add("Live wallpaper: Ink in Water (the cursor stirs the ink)", BuiltInShaders.Source("ink"));
        Add("Music wallpaper: Neon Bars (spectrum bars, peak caps, beat ripple; idles in silence)", BuiltInShaders.Source("neonbars"));
        Add("Overlay: Fireflies (il* helpers are predefined in overlays; light accumulated and sent through ilOut; two sliders)", OverlayExample);
        return sb.ToString();
    }

    /// <summary>The variable part: what to make (or change), with the user's options.</summary>
    public static string UserMessage(ShaderRequest request)
    {
        var sb = new StringBuilder();
        if (request.IsRefine)
        {
            sb.Append("Here is the current ").Append(KindName(request.Kind)).Append(":\n```glsl\n")
              .Append(request.Previous!.Trim()).Append("\n```\n\n")
              .Append("Change it: ").Append(Clean(request.RefineNote!)).Append('\n')
              .Append("Keep everything else as it is unless the change needs it. Return the complete updated shader.\n\n")
              .Append("Original idea: ").Append(Clean(request.Prompt)).Append('\n');
        }
        else
        {
            sb.Append("Make a ").Append(KindName(request.Kind)).Append(".\n")
              .Append("Idea: ").Append(Clean(request.Prompt)).Append('\n');
        }
        sb.Append("Cursor: ").Append(request.Interactivity switch
        {
            Interactivity.Reacts => "reacts gently to the cursor",
            Interactivity.Playful => "playful, clearly responds to the cursor and clicks",
            _ => "none (do not read iPointer, iTrail or iClick)",
        }).Append('\n');
        sb.Append("Palette: ").Append(ShaderPalettes.Describe(request.Palette)).Append('\n');
        sb.Append("Speed: ").Append(request.Speed switch
        {
            MotionSpeed.Still => "still (barely perceptible drift)",
            MotionSpeed.Lively => "lively",
            _ => "calm",
        }).Append('\n');
        if (request.Recipe is { } r) r.AppendTo(sb, Clean);
        if (request.Kind == ShaderKind.Overlay && request.Complements is { Length: > 0 } brief)
            sb.Append("It goes over this live wallpaper, as a matching pair: ").Append(Clean(brief))
              .Append(". Use colours that belong to it (or wavelitTint), complement its motion instead of repeating its subject, and leave its focal area at p = 0 mostly clear.\n");
        sb.Append("Music: ").Append(request.Music is { } m
            ? $"reacts to the music playing ({m.Describe()}); read the music uniforms and idle calmly in silence"
            : "none (do not read the music uniforms)").Append('\n');
        return sb.ToString();
    }

    /// <summary>Tells the model why its last shader was rejected, so it can fix it.</summary>
    public static string FixMessage(string problem)
        => "That shader didn't pass Wavelit's check:\n" + problem.Trim()
           + "\n\nFix it and return the complete corrected shader. Keep the look the same.";

    /// <summary>One paste-ready text for any chat AI (claude.ai, ChatGPT, Gemini, …).</summary>
    public static string ChatPrompt(ShaderRequest request) => ChatSystem + "\n\n# Your task\n" + UserMessage(request);

    /// <summary>What to paste back into the chat AI after a failed check.</summary>
    public static string ChatFixMessage(string problem) => FixMessage(problem) + " Reply with one ```glsl code block.";

    private static string KindName(ShaderKind kind) => kind == ShaderKind.Overlay
        ? "overlay (transparent layer over another wallpaper)"
        : "live wallpaper";

    // Prompts are short single-line text; keep them that way so they can't restructure the message.
    private static string Clean(string text)
    {
        string oneLine = string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return oneLine.Length > ShaderRequest.MaxPromptLength ? oneLine[..ShaderRequest.MaxPromptLength] : oneLine;
    }
}
