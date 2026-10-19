namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// GLSL for the generic particle renderer. Billboard types and combiner processes follow the game's own
/// shaders (see PLAN.md §10); this is an approximation of nn::vfx rendering, not the game's shaders.
/// </summary>
internal static class ParticleShaders
{
    public const string Vertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        layout(location = 3) in vec4 aColor;
        layout(location = 4) in vec4 iPos;
        layout(location = 5) in vec4 iVel;
        layout(location = 6) in vec4 iScale;
        layout(location = 7) in vec4 iRot;
        layout(location = 8) in vec4 iColor0;
        layout(location = 9) in vec4 iColor1;
        layout(location = 10) in vec4 iUv0;
        layout(location = 11) in vec4 iUv1;
        layout(location = 12) in vec4 iUv2;
        layout(location = 13) in vec4 iUvRot;

        uniform mat4 uViewProj;
        uniform vec3 uCamPos;
        uniform vec3 uCamRight;
        uniform vec3 uCamUp;
        uniform vec3 uCamForward;
        uniform mat3 uEmitterRot;
        uniform int uBillboard;
        uniform int uMesh;
        uniform vec2 uPivot;

        out vec4 vColor0;
        out vec4 vColor1;
        out vec4 vVertexColor;
        out vec2 vUv0;
        out vec2 vUv1;
        out vec2 vUv2;

        mat3 rotX(float a) { float c = cos(a), s = sin(a); return mat3(1, 0, 0, 0, c, s, 0, -s, c); }
        mat3 rotY(float a) { float c = cos(a), s = sin(a); return mat3(c, 0, -s, 0, 1, 0, s, 0, c); }
        mat3 rotZ(float a) { float c = cos(a), s = sin(a); return mat3(c, s, 0, -s, c, 0, 0, 0, 1); }
        mat3 rotXYZ(vec3 r) { return rotZ(r.z) * rotY(r.y) * rotX(r.x); }

        vec2 uvOf(vec2 corner, vec4 t, float r)
        {
            float c = cos(r), s = sin(r);
            vec2 q = vec2(corner.x * c - corner.y * s, corner.x * s + corner.y * c);
            return vec2(q.x * t.x + t.z, -q.y * t.y + t.w);
        }

        vec3 safeNormalize(vec3 v, vec3 fallback) { float l = length(v); return l > 1e-5 ? v / l : fallback; }

        void main()
        {
            vec3 pos = iPos.xyz;
            vec3 local;
            vec2 corner;
            if (uMesh == 1)
            {
                local = rotXYZ(iRot.xyz) * (aPos * iScale.xyz);
                corner = vec2(aUv.x - 0.5, 0.5 - aUv.y);
            }
            else
            {
                corner = aPos.xy;
                local = vec3((aPos.xy + uPivot * 0.5) * iScale.xy, 0.0);
            }

            // Basis mapping the particle's local axes to world space, per billboard type.
            vec3 X, Y, Z;
            vec3 up = vec3(0, 1, 0);
            if (uBillboard == 1)            // faces the camera position
            {
                Z = safeNormalize(uCamPos - pos, -uCamForward);
                X = safeNormalize(cross(up, Z), uCamRight);
                Y = cross(Z, X);
            }
            else if (uBillboard == 2 || uBillboard == 7)   // Y billboard (towards camera position / parallel to view)
            {
                vec3 t = uBillboard == 2 ? uCamPos - pos : -uCamForward;
                t.y = 0.0;
                Z = safeNormalize(t, vec3(0, 0, 1));
                Y = up;
                X = cross(Y, Z);
            }
            else if (uBillboard == 3)       // polygon in the emitter's XY plane
            {
                X = uEmitterRot[0]; Y = uEmitterRot[1]; Z = uEmitterRot[2];
            }
            else if (uBillboard == 4)       // polygon in the emitter's XZ plane
            {
                X = uEmitterRot[0]; Y = -uEmitterRot[2]; Z = uEmitterRot[1];
            }
            else if (uBillboard == 5)       // stretched along velocity, facing the camera
            {
                Y = safeNormalize(iVel.xyz, up);
                X = safeNormalize(cross(Y, uCamPos - pos), uCamRight);
                Z = cross(X, Y);
            }
            else if (uBillboard == 6)       // stretched along velocity, independent of the camera
            {
                Y = safeNormalize(iVel.xyz, up);
                vec3 ref = abs(Y.y) < 0.99 ? up : vec3(1, 0, 0);
                X = normalize(cross(Y, ref));
                Z = cross(X, Y);
            }
            else                            // 0: camera-facing billboard
            {
                X = uCamRight; Y = uCamUp; Z = -uCamForward;
            }

            if (uMesh == 0)
                local = (uBillboard == 3 || uBillboard == 4) ? rotXYZ(iRot.xyz) * local
                      : (uBillboard == 5 || uBillboard == 6) ? local
                      : rotZ(iRot.z) * local;

            vec3 world = pos + X * local.x + Y * local.y + Z * local.z;
            gl_Position = uViewProj * vec4(world, 1.0);

            vColor0 = iColor0;
            vColor1 = iColor1;
            vVertexColor = aColor;
            vUv0 = uvOf(corner, iUv0, iUvRot.x);
            vUv1 = uvOf(corner, iUv1, iUvRot.y);
            vUv2 = uvOf(corner, iUv2, iUvRot.z);
        }
        """;

    public const string Fragment = """
        #version 330 core
        in vec4 vColor0;
        in vec4 vColor1;
        in vec4 vVertexColor;
        in vec2 vUv0;
        in vec2 vUv1;
        in vec2 vUv2;

        uniform sampler2D uTex0;
        uniform sampler2D uTex1;
        uniform sampler2D uTex2;
        uniform int uTexCount;
        uniform ivec3 uSquareRgb;
        uniform ivec3 uNormalMap;    // slot holds a signed two-channel normal map (used for lighting, not colour)
        uniform int uColorProcess;
        uniform int uAlphaProcess;
        uniform ivec2 uColorBlend;   // how texture 1 / 2 combine with texture 0: 0 multiply, 1 add, 2 subtract
        uniform ivec2 uAlphaBlend;
        uniform float uAlphaThreshold;

        out vec4 oColor;

        vec4 fetch(sampler2D s, vec2 uv, int square)
        {
            vec4 t = texture(s, uv);
            if (square != 0) t.rgb *= t.rgb;
            return t;
        }

        vec3 blendRgb(vec3 a, vec3 b, int mode) { return mode == 1 ? a + b : mode == 2 ? a - b : a * b; }
        float blendA(float a, float b, int mode) { return mode == 1 ? a + b : mode == 2 ? a - b : a * b; }

        // Approximates the game's custom lit smoke: a key light from the upper left in the quad's tangent space.
        float lighting(vec2 rg)
        {
            vec3 n = vec3(rg, sqrt(clamp(1.0 - dot(rg, rg), 0.0, 1.0)));
            vec3 l = normalize(vec3(-0.45, 0.6, 0.65));
            return 0.45 + 0.65 * clamp(dot(n, l), 0.0, 1.0);
        }

        void main()
        {
            float shade = 1.0;
            vec4 tex = uTexCount > 0 ? fetch(uTex0, vUv0, uSquareRgb.x) : vec4(1.0);
            if (uTexCount > 1)
            {
                vec4 t1 = fetch(uTex1, vUv1, uSquareRgb.y);
                if (uNormalMap.y != 0)
                    shade *= lighting(t1.rg);
                else
                {
                    tex.rgb = blendRgb(tex.rgb, t1.rgb, uColorBlend.x);
                    tex.a = blendA(tex.a, t1.a, uAlphaBlend.x);
                }
            }
            if (uTexCount > 2)
            {
                vec4 t2 = fetch(uTex2, vUv2, uSquareRgb.z);
                if (uNormalMap.z != 0)
                    shade *= lighting(t2.rg);
                else
                {
                    tex.rgb = blendRgb(tex.rgb, t2.rgb, uColorBlend.y);
                    tex.a = blendA(tex.a, t2.a, uAlphaBlend.y);
                }
            }

            vec3 rgb;
            if (uColorProcess == 0)      rgb = vColor0.rgb;
            else if (uColorProcess == 2) rgb = mix(vColor1.rgb, vColor0.rgb, tex.rgb);
            else if (uColorProcess == 3) rgb = vColor0.rgb * tex.rgb + vColor1.rgb;
            else                         rgb = vColor0.rgb * tex.rgb;

            float a;
            float texA = tex.a * vVertexColor.a;
            if (uAlphaProcess == 1)      a = (texA - (1.0 - vColor0.a)) * 2.0;
            else if (uAlphaProcess == 2) a = vColor0.a * tex.r * vVertexColor.a;
            else if (uAlphaProcess == 3) a = (texA - vColor0.a) * vColor1.a;
            else if (uAlphaProcess == 4) a = vColor0.a * vColor1.a * texA;
            else                         a = vColor0.a * texA;
            a = clamp(a, 0.0, 1.0);
            if (a <= uAlphaThreshold || a <= 0.0)
                discard;

            oColor = vec4(clamp(rgb * vVertexColor.rgb * shade, 0.0, 2048.0), a);
        }
        """;

    /// <summary>Full-screen triangle (no vertex buffer) with a vertical gradient, for the background.</summary>
    public const string BackgroundVertex = """
        #version 330 core
        out vec2 vUv;
        void main()
        {
            vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
            vUv = p;
            gl_Position = vec4(p * 2.0 - 1.0, 1.0, 1.0);
        }
        """;

    public const string BackgroundFragment = """
        #version 330 core
        in vec2 vUv;
        uniform vec3 uTop;
        uniform vec3 uBottom;
        out vec4 oColor;
        void main() { oColor = vec4(mix(uBottom, uTop, clamp(vUv.y, 0.0, 1.0)), 1.0); }
        """;

    /// <summary>
    /// Depth buffer → normalized linear depth (0 at the near plane, 1 at the far plane), what the game's particle shaders
    /// sample as sysDepthBufferTexture. Inverts the System.Numerics projection: ndc = f(d − n) / (d(f − n)).
    /// </summary>
    public const string LinearDepthFragment = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uDepth;
        uniform float uNear;
        uniform float uFar;
        layout(location = 0) out vec4 oDepthFlipped;
        layout(location = 1) out vec4 oDepth;
        float linear01(vec2 uv)
        {
            float ndc = texture(uDepth, uv).r * 2.0 - 1.0;
            float d = uFar * uNear / (uFar - ndc * (uFar - uNear));
            return clamp((d - uNear) / (uFar - uNear), 0.0, 1.0);
        }
        void main()
        {
            // 0: upside down, for the translated game (particle) shaders, which compute screen UVs with the origin at the top
            // left as on the Switch. 1: upright, for agl passes compiled from source through their OpenGL path.
            oDepthFlipped = vec4(linear01(vec2(vUv.x, 1.0 - vUv.y)));
            oDepth = vec4(linear01(vUv));
        }
        """;

    public const string TonemapFragment = """
        #version 330 core
        in vec2 vUv;
        uniform sampler2D uHdr;
        uniform float uExposure;
        uniform int uMode; // 0: ACES filmic; 1: clamp + sRGB (how Cafe Shader Studio displays); 2: composed scene over the backdrop
        uniform sampler2D uBackdrop;
        out vec4 oColor;
        vec3 aces(vec3 x) { return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0); }
        vec3 srgb(vec3 x) { return mix(x * 12.92, 1.055 * pow(x, vec3(1.0 / 2.4)) - 0.055, step(0.0031308, x)); }
        void main()
        {
            if (uMode == 2)
            {
                // The game's compose output (display-linear, alpha = scene coverage) over the viewer's backdrop.
                vec4 scene = texture(uHdr, vUv);
                vec3 backdrop = texture(uBackdrop, vUv).rgb;
                oColor = vec4(srgb(clamp(scene.rgb + backdrop * (1.0 - clamp(scene.a, 0.0, 1.0)), 0.0, 1.0)), 1.0);
                return;
            }
            vec3 c = texture(uHdr, vUv).rgb * uExposure;
            oColor = uMode == 1 ? vec4(srgb(clamp(c, 0.0, 1.0)), 1.0) : vec4(pow(aces(c), vec3(1.0 / 2.2)), 1.0);
        }
        """;

    public const string LineVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec4 aColor;
        uniform mat4 uViewProj;
        out vec4 vColor;
        void main() { vColor = aColor; gl_Position = uViewProj * vec4(aPos, 1.0); }
        """;

    public const string LineFragment = """
        #version 330 core
        in vec4 vColor;
        out vec4 oColor;
        void main() { oColor = vColor; }
        """;
}
