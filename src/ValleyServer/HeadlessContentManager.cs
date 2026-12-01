#pragma warning disable SYSLIB0050

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace HeadlessServer
{
    public class HeadlessContentManager : LocalizedContentManager
    {
        private static readonly FieldInfo TextureWidthField =
            typeof(Texture2D).GetField("width", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Texture2D).FullName, "width");

        private static readonly FieldInfo TextureHeightField =
            typeof(Texture2D).GetField("height", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Texture2D).FullName, "height");

        private static readonly Type? LzxDecoderStreamType =
            typeof(ContentManager).Assembly.GetType("MonoGame.Framework.Utilities.LzxDecoderStream");

        private static readonly Type? Lz4DecoderStreamType =
            typeof(ContentManager).Assembly.GetType("MonoGame.Framework.Utilities.Lz4DecoderStream");

        private static readonly ConcurrentDictionary<string, Point> DimensionCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, Texture2D> TextureCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, (int Width, int Height, Color[] Pixels)> PixelCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static bool _loggedResolvedPath;

        public static string ResolvedContentRoot { get; private set; } = "";

        public HeadlessContentManager(IServiceProvider serviceProvider, string rootDirectory)
            : base(serviceProvider, rootDirectory)
        {
            // Content is not part of the repository. Resolve it from the configured path
            // first, then from the published directory and the common Steam locations.
            // ConfigLoader has already merged the VALLEY_CONTENT_PATH environment
            // variable over config.json, so the configured value is authoritative here.
            string? configuredPath = ServerConfig.Current.Paths.ContentPath;
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string?[] possiblePaths = new[]
            {
                configuredPath,
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Content"),
                Path.Combine(Environment.CurrentDirectory, "Content"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Stardew Valley", "Content"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "StardewValley", "Content"),
                Path.Combine(programFiles, "Steam", "steamapps", "common", "Stardew Valley", "Content"),
                Path.Combine(programFilesX86, "Steam", "steamapps", "common", "Stardew Valley", "Content")
            };

            foreach (string? path in possiblePaths)
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                {
                    _CachedContentRoot = Path.GetFullPath(path);
                    ResolvedContentRoot = _CachedContentRoot;
                    break;
                }
            }

            if (string.IsNullOrEmpty(_CachedContentRoot))
            {
                // Keep the conventional path so the eventual load error names the expected
                // location, but report the actionable configuration knob to the operator.
                _CachedContentRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Content"));
                ResolvedContentRoot = _CachedContentRoot;
                Log.Error("Content", "Content not found. Set Paths.ContentPath in config.json (or VALLEY_CONTENT_PATH), or install Content beside the server.");
            }

            if (!_loggedResolvedPath)
            {
                _loggedResolvedPath = true;
                Log.Info("Content", $"Content path resolved to: {_CachedContentRoot}");
            }
        }

        public override LocalizedContentManager CreateTemporary()
        {
            return new HeadlessContentManager(base.ServiceProvider, base.RootDirectory);
        }

        private string ResolveAssetPath(string assetName)
        {
            string suffix = assetName;
            if (suffix.StartsWith("Content/", StringComparison.OrdinalIgnoreCase) ||
                suffix.StartsWith("Content\\", StringComparison.OrdinalIgnoreCase))
            {
                suffix = suffix.Substring(8);
            }

            // Game asset names are Windows-style even when the server runs on Linux.
            // A backslash is a legal filename character on Unix, so Path.Combine alone
            // would look for e.g. "Content/Data\\Objects" instead of "Data/Objects.xnb".
            suffix = suffix.Replace('\\', Path.DirectorySeparatorChar)
                           .Replace('/', Path.DirectorySeparatorChar)
                           .TrimStart(Path.DirectorySeparatorChar);

            string path = Path.GetFullPath(Path.Combine(_CachedContentRoot, suffix));
            string root = Path.GetFullPath(_CachedContentRoot)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            StringComparison pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (!path.StartsWith(root, pathComparison))
            {
                throw new ContentLoadException($"Asset path escapes the Content directory: '{assetName}'.");
            }

            if (!File.Exists(path) && File.Exists(path + ".xnb"))
            {
                path += ".xnb";
            }

            return path;
        }

        protected override Stream OpenStream(string assetName)
        {
            return File.OpenRead(ResolveAssetPath(assetName));
        }

        private Texture2D GetOrCreateHeadlessTexture(string? assetName)
        {
            string normalizedKey = string.IsNullOrWhiteSpace(assetName) ? "__null__" : NormalizeAssetKey(assetName);
            if (TextureCache.TryGetValue(normalizedKey, out Texture2D? cached))
                return cached;

            Point dims = string.IsNullOrWhiteSpace(assetName)
                ? new Point(1280, 1280)
                : DimensionCache.GetOrAdd(normalizedKey, _ => ReadXnbTextureDimensions(assetName));
            var texture = (Texture2D)FormatterServices.GetUninitializedObject(typeof(Texture2D));
            TextureWidthField.SetValue(texture, dims.X);
            TextureHeightField.SetValue(texture, dims.Y);
            texture.Name = assetName ?? "";
            return TextureCache.GetOrAdd(normalizedKey, texture);
        }

        /// <summary>
        /// Reads the exact pixel <c>(Width, Height)</c> from a MonoGame XNB <c>Texture2D</c> header
        /// without touching a GPU <see cref="GraphicsDevice"/> or decoding megabytes of pixel data.
        /// Crucial because Stardew Valley computes <c>Furniture.sourceRect</c> and tilesheet grids
        /// on the server using <c>spriteIndex * 16 % texture.Width</c> and syncs those rectangles
        /// over <c>Netcode</c> to all clients!
        /// </summary>
        private Point ReadXnbTextureDimensions(string assetName)
        {
            try
            {
                string fullPath = ResolveAssetPath(assetName);
                if (!File.Exists(fullPath))
                    return new Point(1280, 1280);

                using var fs = File.OpenRead(fullPath);
                using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

                // XNB magic ('X', 'N', 'B'), target platform, format version (5), flags, fileSize
                if (fs.Length < 14 ||
                    br.ReadByte() != 'X' ||
                    br.ReadByte() != 'N' ||
                    br.ReadByte() != 'B')
                {
                    return new Point(1280, 1280);
                }

                _ = br.ReadByte(); // platform
                _ = br.ReadByte(); // version
                byte flags = br.ReadByte();
                int fileSize = br.ReadInt32();

                Stream payloadStream = fs;
                bool ownsPayloadStream = false;
                if ((flags & 0x80) != 0 && LzxDecoderStreamType != null)
                {
                    int decompressedSize = br.ReadInt32();
                    int compressedSize = Math.Max(0, fileSize - 14);
                    payloadStream = (Stream)Activator.CreateInstance(
                        LzxDecoderStreamType,
                        new object[] { fs, decompressedSize, compressedSize })!;
                    ownsPayloadStream = true;
                }
                else if ((flags & 0x40) != 0 && Lz4DecoderStreamType != null)
                {
                    _ = br.ReadInt32(); // decompressedSize
                    long compressedSize = Math.Max(0, fileSize - 14);
                    payloadStream = (Stream)Activator.CreateInstance(
                        Lz4DecoderStreamType,
                        new object[] { fs, compressedSize })!;
                    ownsPayloadStream = true;
                }

                try
                {
                    using var pr = new BinaryReader(payloadStream, Encoding.UTF8, leaveOpen: true);
                    int readerCount = pr.Read7BitEncodedInt();
                    var readerNames = new string[readerCount];
                    for (int i = 0; i < readerCount; i++)
                    {
                        readerNames[i] = pr.ReadString();
                        _ = pr.ReadInt32(); // reader version
                    }

                    _ = pr.Read7BitEncodedInt(); // sharedResourceCount
                    int primaryTypeIndex = pr.Read7BitEncodedInt();
                    if (primaryTypeIndex >= 1 &&
                        primaryTypeIndex <= readerCount &&
                        readerNames[primaryTypeIndex - 1].Contains("Texture2DReader", StringComparison.Ordinal))
                    {
                        _ = pr.ReadInt32(); // SurfaceFormat
                        int width = pr.ReadInt32();
                        int height = pr.ReadInt32();
                        if (width > 0 && height > 0)
                            return new Point(width, height);
                    }
                }
                finally
                {
                    if (ownsPayloadStream)
                        payloadStream.Dispose();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Content", $"Failed to read XNB dimensions for '{assetName}': {ex.Message}");
            }

            return new Point(1280, 1280);
        }

        private static string NormalizeAssetKey(string assetName) =>
            assetName.Replace('\\', '/').TrimStart('/');

        /// <summary>
        /// Decodes and caches the level-0 <see cref="SurfaceFormat.Color"/> RGBA8888 pixels of a MonoGame XNB
        /// <see cref="Texture2D"/> purely on CPU (no <see cref="GraphicsDevice"/>). Used by headless
        /// <c>VolcanoDungeon</c> generation to read <c>VolcanoLayouts\Layouts.xnb</c> without crashing
        /// in <c>Texture2D.GetData</c>.
        /// </summary>
        public bool TryReadXnbTexturePixels(string assetName, out int width, out int height, out Color[] pixels)
        {
            width = 0;
            height = 0;
            pixels = Array.Empty<Color>();
            if (string.IsNullOrWhiteSpace(assetName))
                return false;

            string key = NormalizeAssetKey(assetName);
            if (PixelCache.TryGetValue(key, out var cached))
            {
                width = cached.Width;
                height = cached.Height;
                pixels = cached.Pixels;
                return true;
            }

            try
            {
                string fullPath = ResolveAssetPath(assetName);
                if (!File.Exists(fullPath))
                    return false;

                using var fs = File.OpenRead(fullPath);
                using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
                if (fs.Length < 14 ||
                    br.ReadByte() != 'X' ||
                    br.ReadByte() != 'N' ||
                    br.ReadByte() != 'B')
                {
                    return false;
                }

                _ = br.ReadByte(); // platform
                _ = br.ReadByte(); // version
                byte flags = br.ReadByte();
                int fileSize = br.ReadInt32();

                Stream payloadStream = fs;
                bool ownsPayloadStream = false;
                if ((flags & 0x80) != 0 && LzxDecoderStreamType != null)
                {
                    int decompressedSize = br.ReadInt32();
                    int compressedSize = Math.Max(0, fileSize - 14);
                    payloadStream = (Stream)Activator.CreateInstance(
                        LzxDecoderStreamType,
                        new object[] { fs, decompressedSize, compressedSize })!;
                    ownsPayloadStream = true;
                }
                else if ((flags & 0x40) != 0 && Lz4DecoderStreamType != null)
                {
                    _ = br.ReadInt32(); // decompressedSize
                    long compressedSize = Math.Max(0, fileSize - 14);
                    payloadStream = (Stream)Activator.CreateInstance(
                        Lz4DecoderStreamType,
                        new object[] { fs, compressedSize })!;
                    ownsPayloadStream = true;
                }

                try
                {
                    using var pr = new BinaryReader(payloadStream, Encoding.UTF8, leaveOpen: true);
                    int readerCount = pr.Read7BitEncodedInt();
                    var readerNames = new string[readerCount];
                    for (int i = 0; i < readerCount; i++)
                    {
                        readerNames[i] = pr.ReadString();
                        _ = pr.ReadInt32();
                    }

                    _ = pr.Read7BitEncodedInt(); // sharedResourceCount
                    int primaryTypeIndex = pr.Read7BitEncodedInt();
                    if (primaryTypeIndex < 1 ||
                        primaryTypeIndex > readerCount ||
                        !readerNames[primaryTypeIndex - 1].Contains("Texture2DReader", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    int surfaceFormat = pr.ReadInt32();
                    int w = pr.ReadInt32();
                    int h = pr.ReadInt32();
                    int mipCount = pr.ReadInt32();
                    if (surfaceFormat != 0 || w <= 0 || h <= 0 || mipCount < 1)
                        return false;

                    int dataSize = pr.ReadInt32();
                    int expectedBytes = w * h * 4;
                    if (dataSize < expectedBytes)
                        return false;

                    byte[] raw = pr.ReadBytes(expectedBytes);
                    if (raw.Length < expectedBytes)
                        return false;

                    var decoded = new Color[w * h];
                    for (int i = 0, p = 0; i < decoded.Length; i++, p += 4)
                    {
                        decoded[i] = new Color(raw[p], raw[p + 1], raw[p + 2], raw[p + 3]);
                    }

                    PixelCache[key] = (w, h, decoded);
                    width = w;
                    height = h;
                    pixels = decoded;
                    return true;
                }
                finally
                {
                    if (ownsPayloadStream)
                        payloadStream.Dispose();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Content", $"Failed to decode XNB pixels for '{assetName}': {ex.Message}");
                return false;
            }
        }

        public override T Load<T>(string assetName)
        {
            if (typeof(T) == typeof(Texture2D))
            {
                return (T)(object)GetOrCreateHeadlessTexture(assetName);
            }
            if (typeof(T) == typeof(SpriteFont))
            {
                return (T)(object)FormatterServices.GetUninitializedObject(typeof(SpriteFont));
            }
            return base.Load<T>(assetName);
        }

        public override T Load<T>(string assetName, LanguageCode language)
        {
            if (typeof(T) == typeof(Texture2D))
            {
                return (T)(object)GetOrCreateHeadlessTexture(assetName);
            }
            if (typeof(T) == typeof(SpriteFont))
            {
                return (T)(object)FormatterServices.GetUninitializedObject(typeof(SpriteFont));
            }
            return base.Load<T>(assetName, language);
        }

        public override T LoadImpl<T>(string baseAssetName, string localizedAssetName, LanguageCode languageCode)
        {
            if (typeof(T) == typeof(Texture2D))
            {
                string target = !string.IsNullOrWhiteSpace(localizedAssetName) && File.Exists(ResolveAssetPath(localizedAssetName))
                    ? localizedAssetName
                    : baseAssetName;
                return (T)(object)GetOrCreateHeadlessTexture(target);
            }
            if (typeof(T) == typeof(SpriteFont))
            {
                return (T)(object)FormatterServices.GetUninitializedObject(typeof(SpriteFont));
            }
            return base.LoadImpl<T>(baseAssetName, localizedAssetName, languageCode);
        }

        public override bool DoesAssetExist<T>(string assetName)
        {
            if (string.IsNullOrWhiteSpace(assetName))
                return false;

            try
            {
                if (base.DoesAssetExist<T>(assetName))
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }

            try
            {
                return File.Exists(ResolveAssetPath(assetName));
            }
            catch
            {
                return false;
            }
        }
    }
}
