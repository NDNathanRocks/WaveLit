namespace Wavelit.Core.Create.Shaders;

/// <summary>
/// Wavelit's building blocks for AI-written shaders (round 14): small, tested, cheap GLSL helpers the model calls
/// instead of rewriting noise, palettes, glow and tone mapping (where most errors and slow code came from). The GLSL
/// lives in Web/shader-runtime.js (WL_LIB); the runtime adds only the blocks a shader calls and doesn't define itself.
/// <see cref="Names"/> must match WL_LIB (a test checks), and <see cref="Reference"/> is what the prompt teaches.
/// </summary>
public static class ShaderBlocks
{
    public static readonly IReadOnlyList<string> Names =
    [
        "wlHash", "wlHash2", "wlNoise", "wlFbm", "wlPalette", "wlTonemap", "wlGrain", "wlGlow", "wlStars", "wlSpace", "wlRot",
    ];

    /// <summary>The blocks' signatures with one line each on what they do (part of the byte-stable prompt).</summary>
    public const string Reference = """
            float wlHash(vec2 p);                 // 0..1 hash
            vec2  wlHash2(vec2 p);                // two 0..1 hashes
            float wlNoise(vec2 p);                // smooth value noise, 0..1
            float wlFbm(vec2 p, int octaves);     // fractal noise 0..1, octaves 1..6 (3-4 is plenty)
            vec3  wlPalette(float t, vec3 a, vec3 b, vec3 c, vec3 d);  // cosine palette a + b*cos(6.2832*(c*t + d))
            vec3  wlTonemap(vec3 col);            // soft filmic shoulder: bright light never clips
            vec3  wlGrain(vec3 col, vec2 fragCoord);  // 1-2 levels of grain against banding in gradients
            float wlGlow(float d, float r);       // crisp core of radius r plus a soft bloom, for points and lines
            float wlStars(vec2 p, float density); // twinkling star field in wlSpace units (density about 20..120)
            vec2  wlSpace(vec2 fragCoord);        // (fragCoord - iFocus.xy) / iFocus.z, the multi-monitor mapping
            mat2  wlRot(float angle);
        """;
}
