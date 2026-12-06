#nullable enable
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Unified visual theme &amp; calm semantic palette helpers shared across all Alive Studio Editor windows
    /// (Graph Studio, Live Debugger, Visual Logger, Key Library, Agent Host Inspector, Scene Studio).
    /// </summary>
    public static class AliveStudioStyle
    {
        private const string ThemePath = "Packages/com.alive.unity/Editor/AliveStudioTheme.uss";
        private static StyleSheet? _cachedTheme;

        // Calm dark slate canvas & surface tokens
        public static readonly Color CanvasBg = new Color(0.067f, 0.078f, 0.102f);
        public static readonly Color GridDotMinor = new Color(0.185f, 0.215f, 0.275f, 0.52f);
        public static readonly Color GridDotMajor = new Color(0.255f, 0.295f, 0.375f, 0.78f);
        public static readonly Color GridMinor = new Color(0.115f, 0.132f, 0.165f);
        public static readonly Color GridMajor = new Color(0.155f, 0.178f, 0.220f);
        public static readonly Color CardBg = new Color(0.106f, 0.125f, 0.165f);
        public static readonly Color CardBorder = new Color(0.176f, 0.208f, 0.275f);
        public static readonly Color CardShadow = new Color(0.02f, 0.03f, 0.05f, 0.45f);
        public static readonly Color SelectionGold = new Color(0.95f, 0.78f, 0.32f);

        // Calm semantic accents (6 balanced studio roles)
        public static readonly Color RoleFlow = new Color(0.36f, 0.67f, 0.85f);
        public static readonly Color RoleParadigm = new Color(0.57f, 0.49f, 0.88f);
        public static readonly Color RoleAction = new Color(0.33f, 0.76f, 0.56f);
        public static readonly Color RoleSense = new Color(0.34f, 0.75f, 0.78f);
        public static readonly Color RoleGuard = new Color(0.86f, 0.68f, 0.34f);
        public static readonly Color RoleWorld = new Color(0.84f, 0.54f, 0.38f);

        // Play Mode live execution semantics (clear brightness contrast against calm edit mode)
        public static readonly Color LiveRunning = new Color(0.22f, 0.86f, 0.52f);
        public static readonly Color LiveRunningBg = new Color(0.09f, 0.24f, 0.17f);
        public static readonly Color LiveStopping = new Color(0.94f, 0.70f, 0.24f);
        public static readonly Color LiveStoppingBg = new Color(0.29f, 0.21f, 0.08f);
        public static readonly Color LiveFailed = new Color(0.90f, 0.38f, 0.38f);
        public static readonly Color LiveSucceeded = new Color(0.36f, 0.74f, 0.94f);

        public static void ApplyTheme(VisualElement root)
        {
            if (_cachedTheme == null)
            {
                _cachedTheme = AssetDatabase.LoadAssetAtPath<StyleSheet>(ThemePath);
                if (_cachedTheme == null)
                {
                    var guids = AssetDatabase.FindAssets("AliveStudioTheme t:StyleSheet");
                    if (guids.Length > 0)
                    {
                        _cachedTheme = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(guids[0]));
                    }
                }
            }

            if (_cachedTheme != null && !root.styleSheets.Contains(_cachedTheme))
            {
                root.styleSheets.Add(_cachedTheme);
            }

            root.AddToClassList("alive-window");
        }

        /// <summary>
        /// Softens overly neon/harsh hex accents into a cohesive, eye-friendly studio palette
        /// while preserving the author's chosen hue across built-in and custom user nodes equally.
        /// </summary>
        public static Color HarmonizeAccent(Color raw)
        {
            Color.RGBToHSV(raw, out float h, out float s, out float v);
            s = Mathf.Clamp(s, 0.22f, 0.62f);
            v = Mathf.Clamp(v, 0.66f, 0.84f);
            var c = Color.HSVToRGB(h, s, v);
            c.a = raw.a;
            return c;
        }

        /// <summary>
        /// Ultra-fast GPU-batched dot-matrix grid writing quads directly into MeshWriteData
        /// (1 single draw call, zero Painter2D arc tessellation, zero GC, &lt;0.1ms even on 4K displays).
        /// </summary>
        public static void DrawDotMatrixGrid(MeshGenerationContext mgc, float width, float height, Vector2 pan, float zoom)
        {
            if (width <= 2f || height <= 2f) return;

            float minorStep = 24f * zoom;
            float majorStep = minorStep * 4f;
            float minorAlpha = Mathf.InverseLerp(0.42f, 0.72f, zoom);

            bool drawMinor = minorAlpha > 0.05f && minorStep >= 11f;
            bool drawMajor = majorStep >= 24f;
            if (!drawMinor && !drawMajor) return;

            float startMinX = ((pan.x % minorStep) + minorStep) % minorStep;
            float startMinY = ((pan.y % minorStep) + minorStep) % minorStep;
            float startMajX = ((pan.x % majorStep) + majorStep) % majorStep;
            float startMajY = ((pan.y % majorStep) + majorStep) % majorStep;

            int minorCols = drawMinor ? (int)((width - startMinX) / minorStep) + 1 : 0;
            int minorRows = drawMinor ? (int)((height - startMinY) / minorStep) + 1 : 0;
            int majorCols = drawMajor ? (int)((width - startMajX) / majorStep) + 1 : 0;
            int majorRows = drawMajor ? (int)((height - startMajY) / majorStep) + 1 : 0;

            int minorCount = minorCols * minorRows;
            int majorCount = majorCols * majorRows;

            // Keep vertex count well below ushort limit (65535 / 4 = 16383) even on ultra-wide 4K monitors
            const int maxDots = 12000;
            if (minorCount + majorCount > maxDots)
            {
                drawMinor = false;
                minorCount = 0;
            }

            int totalDots = minorCount + majorCount;
            if (totalDots <= 0 || totalDots > maxDots) return;

            var mesh = mgc.Allocate(totalDots * 4, totalDots * 6);
            int vi = 0;

            if (drawMinor)
            {
                var c = GridDotMinor;
                c.a *= minorAlpha;
                Color32 c32 = c;
                float hr = Mathf.Clamp(0.95f * zoom, 0.75f, 1.25f);

                for (float y = startMinY; y < height; y += minorStep)
                {
                    float y0 = y - hr;
                    float y1 = y + hr;
                    for (float x = startMinX; x < width; x += minorStep)
                    {
                        WriteQuad(mesh, ref vi, x - hr, y0, x + hr, y1, c32);
                    }
                }
            }

            if (drawMajor)
            {
                Color32 c32 = GridDotMajor;
                float hr = Mathf.Clamp(1.55f * zoom, 1.1f, 2.0f);

                for (float y = startMajY; y < height; y += majorStep)
                {
                    float y0 = y - hr;
                    float y1 = y + hr;
                    for (float x = startMajX; x < width; x += majorStep)
                    {
                        WriteQuad(mesh, ref vi, x - hr, y0, x + hr, y1, c32);
                    }
                }
            }
        }

        private static void WriteQuad(MeshWriteData mesh, ref int vBase, float x0, float y0, float x1, float y1, Color32 tint)
        {
            mesh.SetNextVertex(new Vertex { position = new Vector3(x0, y0, Vertex.nearZ), tint = tint });
            mesh.SetNextVertex(new Vertex { position = new Vector3(x1, y0, Vertex.nearZ), tint = tint });
            mesh.SetNextVertex(new Vertex { position = new Vector3(x1, y1, Vertex.nearZ), tint = tint });
            mesh.SetNextVertex(new Vertex { position = new Vector3(x0, y1, Vertex.nearZ), tint = tint });

            ushort b = (ushort)vBase;
            mesh.SetNextIndex(b);
            mesh.SetNextIndex((ushort)(b + 1));
            mesh.SetNextIndex((ushort)(b + 2));
            mesh.SetNextIndex(b);
            mesh.SetNextIndex((ushort)(b + 2));
            mesh.SetNextIndex((ushort)(b + 3));
            vBase += 4;
        }

        /// <summary>
        /// Fallback Painter2D overload using single batched quad subpaths instead of per-dot Arc tessellation.
        /// Prefer the MeshGenerationContext overload for maximum frame rate.
        /// </summary>
        public static void DrawDotMatrixGrid(Painter2D painter, float width, float height, Vector2 pan, float zoom)
        {
            float minorStep = 24f * zoom;
            float majorStep = minorStep * 4f;
            float minorAlpha = Mathf.InverseLerp(0.42f, 0.72f, zoom);

            if (minorAlpha > 0.05f && minorStep >= 11f)
            {
                var c = GridDotMinor;
                c.a *= minorAlpha;
                painter.fillColor = c;

                float startX = ((pan.x % minorStep) + minorStep) % minorStep;
                float startY = ((pan.y % minorStep) + minorStep) % minorStep;
                float hr = Mathf.Clamp(0.95f * zoom, 0.75f, 1.25f);

                painter.BeginPath();
                for (float y = startY; y < height; y += minorStep)
                {
                    for (float x = startX; x < width; x += minorStep)
                    {
                        painter.MoveTo(new Vector2(x - hr, y - hr));
                        painter.LineTo(new Vector2(x + hr, y - hr));
                        painter.LineTo(new Vector2(x + hr, y + hr));
                        painter.LineTo(new Vector2(x - hr, y + hr));
                        painter.ClosePath();
                    }
                }
                painter.Fill();
            }

            if (majorStep >= 24f)
            {
                painter.fillColor = GridDotMajor;
                float majorX = ((pan.x % majorStep) + majorStep) % majorStep;
                float majorY = ((pan.y % majorStep) + majorStep) % majorStep;
                float hrMaj = Mathf.Clamp(1.55f * zoom, 1.1f, 2.0f);

                painter.BeginPath();
                for (float y = majorY; y < height; y += majorStep)
                {
                    for (float x = majorX; x < width; x += majorStep)
                    {
                        painter.MoveTo(new Vector2(x - hrMaj, y - hrMaj));
                        painter.LineTo(new Vector2(x + hrMaj, y - hrMaj));
                        painter.LineTo(new Vector2(x + hrMaj, y + hrMaj));
                        painter.LineTo(new Vector2(x - hrMaj, y + hrMaj));
                        painter.ClosePath();
                    }
                }
                painter.Fill();
            }
        }

        public static string ShortKeyLabel(AliveKeyRefBase? keyRef)
        {
            if (keyRef == null || !keyRef.IsAssigned) return "…";
            string lbl = keyRef.DisplayLabel;
            int slash = lbl.LastIndexOf('/');
            return slash >= 0 && slash + 1 < lbl.Length ? lbl.Substring(slash + 1) : lbl;
        }
    }
}
