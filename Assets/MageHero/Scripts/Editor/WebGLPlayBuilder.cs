#if UNITY_EDITOR
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace MageHero.EditorTools
{
    /// Compila el juego para WebGL y lo empaqueta en un .zip listo para subir a Unity Play (play.unity.com).
    /// Menú: Tools > Mage Hero > Build WebGL para Unity Play
    public static class WebGLPlayBuilder
    {
        const string BuildDir = "Build/WebGL";
        const string ZipPath = "Build/MageHero_WebGL.zip";

        // Shaders que el juego busca por nombre en tiempo de ejecución (Shader.Find).
        // Si no se incluyen, la build los elimina y los objetos salen rosados o invisibles.
        static readonly string[] RuntimeShaders =
        {
            "MageHero/ToonLit",
            "Universal Render Pipeline/Unlit",
            "Universal Render Pipeline/Lit",
            "Universal Render Pipeline/Particles/Unlit",
            "Sprites/Default",
            "UI/Default",
        };

        [MenuItem("Tools/Mage Hero/Build WebGL para Unity Play")]
        public static void Build()
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WebGL, BuildTarget.WebGL))
            {
                EditorUtility.DisplayDialog("Falta el módulo WebGL",
                    "Instala 'Web Build Support' desde Unity Hub > Installs > (tu versión) > Add modules, y vuelve a intentarlo.", "OK");
                return;
            }

            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (scenes.Length == 0) { Debug.LogError("[MageHero] No hay escenas en Build Settings."); return; }

            IncludeRuntimeShaders();

            // Unity Play funciona mejor sin compresión propia de Unity (el .zip ya comprime).
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
            PlayerSettings.WebGL.decompressionFallback = false;
            PlayerSettings.WebGL.dataCaching = true;
            if (string.IsNullOrEmpty(PlayerSettings.productName)) PlayerSettings.productName = "Mage Hero";

            if (Directory.Exists(BuildDir)) Directory.Delete(BuildDir, true);
            Directory.CreateDirectory(BuildDir);

            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = BuildDir,
                target = BuildTarget.WebGL,
                targetGroup = BuildTargetGroup.WebGL,
                options = BuildOptions.None,
            });

            if (report.summary.result != BuildResult.Succeeded)
            {
                Debug.LogError($"[MageHero] La build WebGL falló: {report.summary.result}, {report.summary.totalErrors} errores. Revisa la consola.");
                EditorUtility.DisplayDialog("Build WebGL", "La build falló. Revisa la consola.", "OK");
                return;
            }

            if (File.Exists(ZipPath)) File.Delete(ZipPath);
            ZipFile.CreateFromDirectory(BuildDir, ZipPath, System.IO.Compression.CompressionLevel.Optimal, false);

            string full = Path.GetFullPath(ZipPath);
            long mb = new FileInfo(full).Length / (1024 * 1024);
            Debug.Log($"[MageHero] Build WebGL lista ({report.summary.totalTime:mm\\:ss}). Zip para Unity Play: {full} ({mb} MB)");
            EditorUtility.RevealInFinder(full);
            EditorUtility.DisplayDialog("Build WebGL lista",
                $"Zip para Unity Play:\n{full}\n({mb} MB)\n\nSúbelo en play.unity.com > Upload > WebGL (.zip).", "OK");
        }

        static void IncludeRuntimeShaders()
        {
            var gs = AssetDatabase.LoadAssetAtPath<GraphicsSettings>("ProjectSettings/GraphicsSettings.asset");
            if (gs == null) return;
            var so = new SerializedObject(gs);
            var list = so.FindProperty("m_AlwaysIncludedShaders");
            if (list == null) return;

            foreach (var name in RuntimeShaders)
            {
                var sh = Shader.Find(name);
                if (sh == null) continue;
                bool present = false;
                for (int i = 0; i < list.arraySize; i++)
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == sh) { present = true; break; }
                if (present) continue;
                list.InsertArrayElementAtIndex(list.arraySize);
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = sh;
                Debug.Log($"[MageHero] Shader incluido en la build: {name}");
            }
            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
        }
    }
}
#endif
