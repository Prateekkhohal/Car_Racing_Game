using UnityEditor;
using UnityEngine;

/// Import settings for the Apex Line textures in Resources/Racer (Poly Haven CC0 maps and the HDRI sky):
/// "_nor" files become normal maps, everything is mipmapped with anisotropic 4, the HDRI is a 2D equirect texture
/// stored as shared-exponent RGB (half the memory of RGBAHalf) with no mips (they would seam at the wrap).
public class RacerImport : AssetPostprocessor
{
    void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith("Assets/Resources/Racer/")) return;
        var ti = (TextureImporter)assetImporter;
        string name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
        ti.isReadable = false;
        ti.wrapMode = TextureWrapMode.Repeat;
        ti.filterMode = FilterMode.Trilinear;
        ti.anisoLevel = 4;
        if (assetPath.EndsWith(".hdr"))
        {
            ti.textureShape = TextureImporterShape.Texture2D;
            ti.sRGBTexture = false;
            ti.mipmapEnabled = false;
            ti.maxTextureSize = 2048;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.filterMode = FilterMode.Bilinear;
            ti.anisoLevel = 0;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            var ps = ti.GetDefaultPlatformTextureSettings();
            ps.format = TextureImporterFormat.RGB9E5;
            ps.textureCompression = TextureImporterCompression.Uncompressed;
            ti.SetPlatformTextureSettings(ps);
            var web = ti.GetPlatformTextureSettings("WebGL");
            web.overridden = true; web.maxTextureSize = 2048; web.format = TextureImporterFormat.RGB9E5;
            ti.SetPlatformTextureSettings(web);
            return;
        }
        ti.mipmapEnabled = true;
        ti.textureType = name.EndsWith("_nor") ? TextureImporterType.NormalMap : TextureImporterType.Default;
        ti.maxTextureSize = name.StartsWith("asphalt") ? 2048 : 1024;
        ti.textureCompression = TextureImporterCompression.Compressed;
        if (name.StartsWith("fir_atlas"))
        {
            ti.alphaIsTransparency = true;
            ti.mipMapsPreserveCoverage = true;   // keeps leaf cards from thinning out at distance
            ti.alphaTestReferenceValue = .5f;
        }
    }
}
