using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Max;
using Autodesk.Max.Plugins;

namespace JK_glTF_Importer
{
    public class GltfSceneImport : SceneImport
    {
        public static void TracePublic(string msg) => Trace(msg);

        private static void Trace(string msg)
        {
            try
            {
                string logDir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "JK_glTF_Importer");
                System.IO.Directory.CreateDirectory(logDir);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(logDir, "trace.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff ") + msg + Environment.NewLine);
            }
            catch { }
        }

        public override int ExtCount { get { Trace("ExtCount"); return 2; } }

        public override string Ext(int i)
        {
            Trace($"Ext({i})");
            return i == 0 ? "GLB" : "GLTF";
        }

        public override string LongDesc { get { Trace("LongDesc"); return "glTF 2.0 Scene Importer (GLB/GLTF)"; } }
        public override string ShortDesc { get { Trace("ShortDesc"); return "glTF 2.0"; } }
        public override string AuthorName => "JK Tools";
        public override string CopyrightMessage => "Copyright (c) 2026 JK Tools";
        public override string OtherMessage1() => "Supports glTF 2.0 (.glb / .gltf) meshes, PBR materials, skins, morphs, animations, cameras & lights.";
        public override string OtherMessage2() => "";
        public override uint Version => 100;

        public override void ShowAbout(IntPtr hWnd)
        {
            MessageBox.Show(
                "JK glTF 2.0 Importer v1.0\nSupports .glb and .gltf files (meshes, PBR materials, skins, morph targets, animations, cameras, lights).",
                "About glTF 2.0 Importer",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        public override int ZoomExtents => 0;

        public override int DoImport(string name, IImpInterface ii, IInterface i, bool suppressPrompts)
        {
            Trace($"DoImport({name}, suppress={suppressPrompts})");
            try
            {
                ImportOptions opts = ImportOptions.LoadSaved();

                if (!suppressPrompts)
                {
                    // Load metadata quickly for dialog preview
                    GltfDocument metaDoc = GltfDocument.Load(name, metadataOnly: true);

                    var dlg = new ImportDialog(metaDoc, opts);
                    if (i != null && i.MAXHWnd != IntPtr.Zero)
                    {
                        new WindowInteropHelper(dlg).Owner = i.MAXHWnd;
                    }

                    bool? result = dlg.ShowDialog();
                    if (result != true)
                        return 2; // IMPEXP_CANCEL

                    opts = dlg.Options;
                }

                // Load full glTF document with buffers
                GltfDocument fullDoc = GltfDocument.Load(name, metadataOnly: false);
                var builder = new MaxSceneBuilder(fullDoc, opts);
                builder.Build();

                return 1; // IMPEXP_SUCCESS
            }
            catch (Exception ex)
            {
                try
                {
                    string logDir = System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "JK_glTF_Importer");
                    System.IO.Directory.CreateDirectory(logDir);
                    System.IO.File.WriteAllText(
                        System.IO.Path.Combine(logDir, "last_error.log"),
                        ex.ToString());
                }
                catch { }

                if (!suppressPrompts)
                {
                    MessageBox.Show(
                        $"Failed to import glTF/GLB file:\n{ex.Message}",
                        "glTF 2.0 Import Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
                return 0; // IMPEXP_FAIL
            }
        }
    }

    public class GltfSceneImportClassDesc : Autodesk.Max.Plugins.ClassDesc
    {
        private readonly IClass_ID _classId;

        public GltfSceneImportClassDesc()
        {
            _classId = GlobalInterface.Instance.Class_ID.Create(0x4A4B676C, 0x54463230); // "JKglTF20"
        }

        public override string Category => "Scene Import";
        public override IClass_ID ClassID => _classId;
        public override string ClassName => "JK_glTF_Importer";
        public override string NonLocalizedClassName => "JK_glTF_Importer";
        public override string InternalName => "JK_glTF_Importer";
        public override bool IsPublic => true;
        public override SClass_ID SuperClassID => SClass_ID.SceneImport;

        public override object Create(bool loading)
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JK_glTF_Importer", "trace.log"),
                DateTime.Now.ToString("HH:mm:ss.fff ") + $"ClassDesc.Create({loading})\n");
            return new GltfSceneImport();
        }
    }

    public class PluginEntry : IPlugin
    {
        private static bool _registered = false;
        private static GltfSceneImportClassDesc _classDesc;

        public void Initialize(IGlobal global, ISynchronizeInvoke sync)
        {
            Register();
        }

        public void Cleanup()
        {
        }

        public static void Register()
        {
            if (_registered) return;
            _classDesc = new GltfSceneImportClassDesc();
            int res = GlobalInterface.Instance.COREInterface.AddClass(_classDesc);
            _registered = true;
            try
            {
                string logDir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "JK_glTF_Importer");
                System.IO.Directory.CreateDirectory(logDir);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(logDir, "trace.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff ") + $"Register() AddClass={res}\n");
            }
            catch { }
        }
        public static int RunImport(string path, bool suppressPrompts)
        {
            GltfSceneImport.TracePublic($"RunImport({path}, suppress={suppressPrompts})");
            try
            {
                ImportOptions opts = ImportOptions.LoadSaved();

                if (!suppressPrompts)
                {
                    GltfSceneImport.TracePublic("RunImport: loading metadata...");
                    GltfDocument metaDoc = GltfDocument.Load(path, metadataOnly: true);
                    GltfSceneImport.TracePublic("RunImport: showing dialog...");
                    var dlg = new ImportDialog(metaDoc, opts);
                    try
                    {
                        var core = GlobalInterface.Instance.COREInterface;
                        if (core != null && core.MAXHWnd != IntPtr.Zero)
                            new WindowInteropHelper(dlg).Owner = core.MAXHWnd;
                    }
                    catch { }

                    bool? result = dlg.ShowDialog();
                    GltfSceneImport.TracePublic($"RunImport: dialog result={result}");
                    if (result != true)
                        return 2; // IMPEXP_CANCEL

                    opts = dlg.Options;
                }

                GltfSceneImport.TracePublic("RunImport: loading full doc...");
                GltfDocument fullDoc = GltfDocument.Load(path, metadataOnly: false);
                GltfSceneImport.TracePublic("RunImport: building scene...");
                var builder = new MaxSceneBuilder(fullDoc, opts);
                builder.Build();
                GltfSceneImport.TracePublic("RunImport: build complete.");

                return 1; // IMPEXP_SUCCESS
            }
            catch (Exception ex)
            {
                try
                {
                    string logDir = System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "JK_glTF_Importer");
                    System.IO.Directory.CreateDirectory(logDir);
                    System.IO.File.WriteAllText(
                        System.IO.Path.Combine(logDir, "last_error.log"),
                        ex.ToString());
                }
                catch { }

                if (!suppressPrompts)
                {
                    MessageBox.Show(
                        $"Failed to import glTF/GLB file:\n{ex.Message}",
                        "glTF 2.0 Import Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
                return 0;
            }
        }
    }
}
