using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace JK_glTF_Importer
{
    public partial class ImportDialog : Window
    {
        public ImportOptions Options { get; private set; }
        private readonly GltfDocument _doc;
        private bool _isUpdatingUi = false;

        public ImportDialog(GltfDocument doc, ImportOptions options)
        {
            InitializeComponent();
            _doc = doc;
            Options = options ?? new ImportOptions();

            PopulateMetadata();
            LoadOptionsToUi();
        }

        private void PopulateMetadata()
        {
            if (_doc == null) return;

            TxtFileName.Text = Path.GetFileName(_doc.FilePath);
            string gen = string.IsNullOrEmpty(_doc.Generator) ? "Unknown Generator" : _doc.Generator;
            TxtAssetInfo.Text = $"glTF {_doc.Version}  |  Generator: {gen}";
            if (!string.IsNullOrEmpty(_doc.Copyright))
                TxtAssetInfo.Text += $"  |  {_doc.Copyright}";

            TxtSceneStats.Text =
                $"Meshes: {_doc.Meshes.Count}   |   Materials: {_doc.Materials.Count}   |   Textures: {_doc.Textures.Count}   |   Nodes: {_doc.Nodes.Count}\n" +
                $"Skins: {_doc.Skins.Count}   |   Animations: {_doc.Animations.Count}   |   Cameras: {_doc.Cameras.Count}   |   Lights: {_doc.Lights.Count}";

            if (_doc.HasDracoMeshes)
                DracoWarningBanner.Visibility = Visibility.Visible;

            CmbAnimationClip.Items.Clear();
            var allItem = new ComboBoxItem { Content = $"All Animations ({_doc.Animations.Count})", Tag = -1 };
            CmbAnimationClip.Items.Add(allItem);

            for (int i = 0; i < _doc.Animations.Count; i++)
            {
                string animName = string.IsNullOrEmpty(_doc.Animations[i].Name) ? $"Animation_{i}" : _doc.Animations[i].Name;
                CmbAnimationClip.Items.Add(new ComboBoxItem { Content = $"[{i}] {animName}", Tag = i });
            }
        }

        private void LoadOptionsToUi()
        {
            _isUpdatingUi = true;
            try
            {
                if (CmbPreset.SelectedIndex < 0) CmbPreset.SelectedIndex = 0;
                ChkImportMeshes.IsChecked = Options.ImportMeshes;
                ChkImportNormals.IsChecked = Options.ImportNormals;
                ChkImportTangents.IsChecked = Options.ImportTangents;
                ChkImportAllUVs.IsChecked = Options.ImportAllUVs;
                ChkImportVertexColors.IsChecked = Options.ImportVertexColors;
                ChkWeldVertices.IsChecked = Options.WeldVertices;
                ChkAutoSmooth.IsChecked = Options.AutoSmooth;
                TxtAutoSmoothAngle.Text = Options.AutoSmoothAngle.ToString("0.##", CultureInfo.InvariantCulture);
                ChkInstanceSharedMeshes.IsChecked = Options.InstanceSharedMeshes;
                ChkImportGpuInstancing.IsChecked = Options.ImportGpuInstancing;

                ChkConvertYUpToZUp.IsChecked = Options.ConvertYUpToZUp;
                CmbScaleMode.SelectedIndex = (int)Options.ScaleMode;
                TxtManualScale.Text = Options.ManualScaleFactor.ToString("0.####", CultureInfo.InvariantCulture);
                PanelManualScale.Visibility = Options.ScaleMode == UnitScaleMode.Manual ? Visibility.Visible : Visibility.Collapsed;

                ChkImportMaterials.IsChecked = Options.ImportMaterials;
                CmbMaterialType.SelectedIndex = (int)Options.MaterialType;
                ChkExtractTextures.IsChecked = Options.ExtractEmbeddedTextures;
                CmbTextureMode.SelectedIndex = Options.TextureMode == TextureExtractMode.TempFolder ? 1 : 0;
                ChkApplyTextureTransform.IsChecked = Options.ApplyTextureTransform;
                ChkRespectDoubleSided.IsChecked = Options.RespectDoubleSided;

                ChkImportSkins.IsChecked = Options.ImportSkins;
                CmbBoneStyle.SelectedIndex = (int)Options.BoneStyle;
                ChkImportMorphTargets.IsChecked = Options.ImportMorphTargets;
                ChkImportAnimations.IsChecked = Options.ImportAnimations;

                int clipIdx = Options.SelectedAnimationIndex;
                int comboSel = 0;
                for (int i = 0; i < CmbAnimationClip.Items.Count; i++)
                {
                    if (CmbAnimationClip.Items[i] is ComboBoxItem ci && ci.Tag is int t && t == clipIdx)
                    {
                        comboSel = i;
                        break;
                    }
                }
                CmbAnimationClip.SelectedIndex = comboSel;

                SelectComboByTag(CmbAnimFps, Options.AnimationFps);
                ChkAdjustTimeRange.IsChecked = Options.AdjustSceneTimeRange;

                ChkImportCameras.IsChecked = Options.ImportCameras;
                ChkImportLights.IsChecked = Options.ImportLights;
                ChkImportExtras.IsChecked = Options.ImportExtrasAsUserProps;
                ChkGroupByScene.IsChecked = Options.GroupByScene;
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        private void SaveUiToOptions()
        {
            Options.ImportMeshes = ChkImportMeshes.IsChecked == true;
            Options.ImportNormals = ChkImportNormals.IsChecked == true;
            Options.ImportTangents = ChkImportTangents.IsChecked == true;
            Options.ImportAllUVs = ChkImportAllUVs.IsChecked == true;
            Options.ImportVertexColors = ChkImportVertexColors.IsChecked == true;
            Options.WeldVertices = ChkWeldVertices.IsChecked == true;
            Options.AutoSmooth = ChkAutoSmooth.IsChecked == true;
            if (float.TryParse(TxtAutoSmoothAngle.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float ang))
                Options.AutoSmoothAngle = Math.Max(0f, Math.Min(180f, ang));
            Options.InstanceSharedMeshes = ChkInstanceSharedMeshes.IsChecked == true;
            Options.ImportGpuInstancing = ChkImportGpuInstancing.IsChecked == true;

            Options.ConvertYUpToZUp = ChkConvertYUpToZUp.IsChecked == true;
            Options.ScaleMode = CmbScaleMode.SelectedIndex == 1 ? UnitScaleMode.Manual : UnitScaleMode.AutoFromSystemUnits;
            if (float.TryParse(TxtManualScale.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float sc) && sc > 0f)
                Options.ManualScaleFactor = sc;

            Options.ImportMaterials = ChkImportMaterials.IsChecked == true;
            Options.MaterialType = (MaterialTargetType)Math.Max(0, CmbMaterialType.SelectedIndex);
            Options.ExtractEmbeddedTextures = ChkExtractTextures.IsChecked == true;
            Options.TextureMode = CmbTextureMode.SelectedIndex == 1 ? TextureExtractMode.TempFolder : TextureExtractMode.SubfolderBesideFile;
            Options.ApplyTextureTransform = ChkApplyTextureTransform.IsChecked == true;
            Options.RespectDoubleSided = ChkRespectDoubleSided.IsChecked == true;

            Options.ImportSkins = ChkImportSkins.IsChecked == true;
            Options.BoneStyle = CmbBoneStyle.SelectedIndex == 1 ? BoneStyleMode.DummyHelpers : BoneStyleMode.BlenderLike;
            Options.ImportMorphTargets = ChkImportMorphTargets.IsChecked == true;
            Options.ImportAnimations = ChkImportAnimations.IsChecked == true;

            if (CmbAnimationClip.SelectedItem is ComboBoxItem clipItem && clipItem.Tag is int clipTag)
                Options.SelectedAnimationIndex = clipTag;
            else
                Options.SelectedAnimationIndex = -1;

            if (CmbAnimFps.SelectedItem is ComboBoxItem fpsItem && int.TryParse(fpsItem.Tag?.ToString(), out int fps))
                Options.AnimationFps = fps;
            else
                Options.AnimationFps = 0;

            Options.AdjustSceneTimeRange = ChkAdjustTimeRange.IsChecked == true;

            Options.ImportCameras = ChkImportCameras.IsChecked == true;
            Options.ImportLights = ChkImportLights.IsChecked == true;
            Options.ImportExtrasAsUserProps = ChkImportExtras.IsChecked == true;
            Options.GroupByScene = ChkGroupByScene.IsChecked == true;
        }

        private static void SelectComboByTag(ComboBox cmb, int targetTag)
        {
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                if (cmb.Items[i] is ComboBoxItem ci && int.TryParse(ci.Tag?.ToString(), out int t) && t == targetTag)
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
            if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
        }

        private void CmbPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUi || !IsLoaded || Options == null) return;
            if (CmbPreset.SelectedItem is ComboBoxItem item && item.Tag is string preset)
            {
                Options.ApplyPreset(preset);
                LoadOptionsToUi();
            }
        }

        private void CmbScaleMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PanelManualScale == null) return;
            PanelManualScale.Visibility = CmbScaleMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            Options = new ImportOptions();
            LoadOptionsToUi();
        }

        private void BtnImport_Click(object sender, RoutedEventArgs e)
        {
            SaveUiToOptions();
            Options.Save();
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
