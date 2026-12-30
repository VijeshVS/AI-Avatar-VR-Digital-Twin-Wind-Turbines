// Procedural daytime sky with Rayleigh/Mie atmosphere, sun corona,
// curved-dome cumulus clouds with directional sun shading, and high cirrus wisps.
// Built for URP 6000.x with single-pass stereo VR support and zero texture dependencies.

Shader "VRAR/ProceduralSky"
{
    Properties
    {
        _SunDir ("Sun Direction (To Sun)", Vector) = (-0.43, 0.74, 0.51, 0)
        _ZenithColor ("Zenith Color", Color) = (0.10, 0.29, 0.62, 1)
        _MidSkyColor ("Mid Sky Color", Color) = (0.30, 0.54, 0.80, 1)
        _HorizonColor ("Horizon Haze Color", Color) = (0.68, 0.76, 0.85, 1)
        _GroundColor ("Ground Bounce Color", Color) = (0.20, 0.24, 0.22, 1)
        _SunColor ("Sun Color", Color) = (1.0, 0.95, 0.85, 1)
        _CloudColor ("Cloud Lit Color", Color) = (1.0, 0.99, 0.97, 1)
        _CloudShadowColor ("Cloud Shadow Color", Color) = (0.44, 0.53, 0.66, 1)
        _CloudCoverage ("Cloud Coverage", Range(0, 1)) = 0.48
        _CloudDensity ("Cloud Density", Range(0, 2)) = 1.05
        _CloudSpeed ("Cloud Drift Speed", Range(0, 5)) = 0.65
        _CirrusAmount ("Cirrus Wisps", Range(0, 1)) = 0.45
        _WindDir ("Wind Direction (XZ)", Vector) = (0.82, 0.57, 0, 0)
        _Exposure ("Exposure", Range(0.2, 2.5)) = 1.08
    }

    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off

        Pass
        {
            Name "ProceduralSkyPass"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _SunDir;
                float4 _ZenithColor;
                float4 _MidSkyColor;
                float4 _HorizonColor;
                float4 _GroundColor;
                float4 _SunColor;
                float4 _CloudColor;
                float4 _CloudShadowColor;
                float4 _WindDir;
                float _CloudCoverage;
                float _CloudDensity;
                float _CloudSpeed;
                float _CirrusAmount;
                float _Exposure;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dir        : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.dir = input.positionOS.xyz;
                return output;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);

                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));

                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float FbmCumulus(float2 p)
            {
                float2x2 rot = float2x2(0.80, -0.60, 0.60, 0.80);
                float value = 0.0;
                float amp = 0.52;
                float norm = 0.0;

                [unroll]
                for (int i = 0; i < 5; i++)
                {
                    value += ValueNoise(p) * amp;
                    norm += amp;
                    p = mul(rot, p) * 2.07 + float2(13.7, 7.3);
                    amp *= 0.50;
                }

                return value / max(norm, 0.0001);
            }

            float FbmCirrus(float2 p)
            {
                float2x2 rot = float2x2(0.86, -0.51, 0.51, 0.86);
                float value = 0.0;
                float amp = 0.56;
                float norm = 0.0;

                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    value += ValueNoise(p) * amp;
                    norm += amp;
                    p = mul(rot, p) * 2.18 + float2(5.1, 11.9);
                    amp *= 0.48;
                }

                return value / max(norm, 0.0001);
            }

            float2 DomeProject(float3 dir, float radius, float height)
            {
                float dy = max(dir.y, 0.0);
                float t = sqrt(max(radius * radius * dy * dy + 2.0 * radius * height + height * height, 0.0))
                          - radius * dy;
                return dir.xz * t;
            }

            float CumulusDensity(float2 uv, float2 windOffset, float threshold, float softness, float morph)
            {
                float2 warp = float2(
                    ValueNoise(uv * 0.14 + windOffset * 0.35 + morph),
                    ValueNoise(uv * 0.14 + float2(4.2, -3.1) - windOffset * 0.25 - morph)
                ) - 0.5;

                float baseShape = FbmCumulus(uv * 0.24 + windOffset + warp * 0.95);
                float detail = ValueNoise(uv * 1.12 + windOffset * 1.35 + warp * 1.6);
                float shaped = baseShape - detail * 0.095;
                return saturate(smoothstep(threshold, threshold + softness, shaped));
            }

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 dir = normalize(input.dir);
                float3 sunDir = normalize(_SunDir.xyz + float3(0.0, 0.0001, 0.0));
                float2 wind = normalize(_WindDir.xy + float2(0.0001, 0.0));
                float sunElev = saturate(sunDir.y);

                // --- Atmospheric Rayleigh-like sky dome gradient ---
                float up = saturate(dir.y);
                float midBlend = pow(max(up, 0.0001), 0.42);
                float zenithBlend = pow(max(up, 0.0001), 0.88);
                float3 sky = lerp(_HorizonColor.rgb, _MidSkyColor.rgb, midBlend);
                sky = lerp(sky, _ZenithColor.rgb, zenithBlend);

                // Subtle horizon glow band where scattered sunlight warms the air.
                float horizonGlow = exp(-abs(dir.y) * 9.0);
                float sunDot = max(dot(dir, sunDir), 0.0001);
                float warmFactor = pow(sunDot, 2.2) * (0.45 + 0.55 * (1.0 - sunElev));
                sky = lerp(sky, lerp(_HorizonColor.rgb, _SunColor.rgb, 0.38), horizonGlow * (0.28 + 0.42 * warmFactor));

                // --- Sun scattering aureole & crisp disc ---
                float mieWide = pow(sunDot, 7.0) * 0.22;
                float mieTight = pow(sunDot, 64.0) * 0.65;
                float sunDisc = smoothstep(0.99935, 0.99978, dot(dir, sunDir));
                float aboveHorizonMask = smoothstep(-0.04, 0.03, dir.y);
                sky += _SunColor.rgb * (mieWide + mieTight) * aboveHorizonMask;

                // --- Clouds (only rendered above horizon) ---
                if (dir.y > -0.02)
                {
                    float horizonFade = smoothstep(-0.01, 0.14, dir.y);
                    float sunDim = 1.0;

                    // High-altitude wind-streaked cirrus wisps.
                    float2 cirrusUv = DomeProject(dir, 55.0, 4.2);
                    float2 cirrusStretch = float2(
                        dot(cirrusUv, wind) * 0.26,
                        dot(cirrusUv, float2(-wind.y, wind.x)) * 0.72
                    );
                    float2 cirrusDrift = float2(_Time.y * _CloudSpeed * 0.016, _Time.y * _CloudSpeed * 0.004);
                    float cirrusNoise = FbmCirrus(cirrusStretch * 0.28 + cirrusDrift);
                    float cirrusMask = smoothstep(0.54, 0.86, cirrusNoise) * _CirrusAmount * horizonFade;
                    float3 cirrusTint = lerp(
                        lerp(_MidSkyColor.rgb, float3(0.95, 0.97, 1.0), 0.72),
                        _SunColor.rgb,
                        pow(sunDot, 4.0) * 0.42
                    );
                    sky = lerp(sky, cirrusTint, cirrusMask * 0.58);

                    // Lower billowy cumulus layer on a curved dome.
                    float2 cloudUv = DomeProject(dir, 46.0, 1.9);
                    float2 cumulusDrift = wind * (_Time.y * _CloudSpeed * 0.032);
                    float morph = _Time.y * _CloudSpeed * 0.015;
                    float threshold = lerp(0.70, 0.34, _CloudCoverage);
                    float density = CumulusDensity(cloudUv, cumulusDrift, threshold, 0.22, morph);

                    if (density > 0.002)
                    {
                        // Two-tap directional light march toward the sun for soft self-shadowing.
                        float2 sunStep = sunDir.xz * 0.55;
                        float sampleNear = CumulusDensity(cloudUv + sunStep, cumulusDrift, threshold, 0.22, morph);
                        float sampleFar = CumulusDensity(cloudUv + sunStep * 2.2, cumulusDrift, threshold, 0.22, morph);
                        float shadow = saturate(sampleNear * 0.65 + sampleFar * 0.50);

                        float heightGrad = saturate((density - 0.15) * 1.15);
                        float lightTerm = saturate(1.0 - shadow * 0.82) * lerp(0.76, 1.0, heightGrad);

                        // Bright forward-scattering silver lining near the sun.
                        float silver = pow(sunDot, 10.0) * (1.0 - density * 0.68) * 0.65;
                        float3 ambientShadow = lerp(_CloudShadowColor.rgb, _MidSkyColor.rgb * 1.18, 0.25);
                        float3 cloudCol = lerp(ambientShadow, _CloudColor.rgb, lightTerm);
                        cloudCol += _SunColor.rgb * silver;

                        // Blend distant clouds gracefully into atmospheric horizon haze.
                        float distHaze = smoothstep(0.02, 0.24, dir.y);
                        cloudCol = lerp(_HorizonColor.rgb * 1.03, cloudCol, lerp(0.32, 1.0, distHaze));

                        float alpha = saturate(density * _CloudDensity) * horizonFade;
                        sky = lerp(sky, cloudCol, alpha);
                        sunDim = saturate(1.0 - alpha * 1.15);
                    }

                    // Draw crisp sun disc attenuated by cloud cover.
                    sky += _SunColor.rgb * (sunDisc * 4.5 * sunDim * aboveHorizonMask);
                }

                // --- Smooth ground bounce below horizon ---
                if (dir.y < 0.0)
                {
                    float groundBlend = smoothstep(0.0, 0.35, -dir.y);
                    sky = lerp(_HorizonColor.rgb * 0.86, _GroundColor.rgb, groundBlend);
                }

                // Gentle shoulder so bright sun/clouds stay luminous without clipping flat.
                sky *= _Exposure;
                sky = sky / (1.0 + sky * 0.14) * 1.14;

                return float4(max(sky, 0.0), 1.0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
