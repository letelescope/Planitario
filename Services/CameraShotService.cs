using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Model;
using NINA.Core.Model.Equipment;
using NINA.Equipment.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Image.Interfaces;
using NINA.PlateSolving;
using NINA.PlateSolving.Interfaces;
using NINA.Profile.Interfaces;
using Planitario.Core;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Planitario.Services {

    /// <summary>Dernière prise de vue de la caméra, résolue par astrométrie, à incruster dans la carte.</summary>
    public sealed class CameraShot {
        public BitmapSource Image;          // image étirée et réduite, figée
        public Vec3 CenterJ2000;
        public double PositionAngleDeg;     // même convention que la rotation du cadre de Planitario / NINA
        public double WidthDeg, HeightDeg;
        public bool Flipped;
        public double TargetRotationDeg;    // rotation choisie dans Planitario au moment du pointage
        public DateTime TakenLocal;
        public string FileName;             // image chargée depuis un fichier (null pour une prise de vue)

        /// <summary>Écart caméra − rotation choisie, ramené entre -90° et +90° (un capteur retourné de 180° cadre pareil).</summary>
        public double DifferenceDeg {
            get {
                double d = ((PositionAngleDeg - TargetRotationDeg) % 180 + 180) % 180;
                return d > 90 ? d - 180 : d;
            }
        }

        /// <summary>Écart sur 360°, entre -180° et +180°.</summary>
        public double DifferenceFullDeg {
            get {
                double d = ((PositionAngleDeg - TargetRotationDeg) % 360 + 360) % 360;
                return d > 180 ? d - 360 : d;
            }
        }
    }

    /// <summary>
    /// Récupère la dernière image prise par NINA pendant un « Pointer et centrer » lancé depuis Planitario,
    /// la résout (astrométrie avec les réglages du profil) et la garde pour l'incrustation dans la carte.
    /// </summary>
    public static class CameraShotService {

        private static IImagingMediator imaging;
        private static IPlateSolverFactory solverFactory;
        private static IProfileService profile;
        private static IImageDataFactory imageDataFactory;

        private static volatile bool armed;
        private static IRenderedImage lastImage;

        /// <summary>Prise de vue incrustée (null s'il n'y en a pas).</summary>
        public static CameraShot Current { get; private set; }

        /// <summary>Nouvelle prise de vue incrustée, ou incrustation effacée.</summary>
        public static event EventHandler Changed;

        public static void Initialize(IImagingMediator imagingMediator, IPlateSolverFactory plateSolverFactory, IProfileService profileService,
                                      IImageDataFactory dataFactory) {
            imageDataFactory = dataFactory;
            imaging = imagingMediator;
            solverFactory = plateSolverFactory;
            profile = profileService;
            if (imaging != null) imaging.ImagePrepared += OnImagePrepared;
        }

        public static void Shutdown() {
            if (imaging != null) imaging.ImagePrepared -= OnImagePrepared;
        }

        /// <summary>À appeler juste avant un « Pointer et centrer » : on garde les images prises à partir de maintenant.</summary>
        public static void Arm() {
            lastImage = null;
            armed = true;
        }

        public static void Disarm() => armed = false;

        private static void OnImagePrepared(object sender, ImagePreparedEventArgs e) {
            // seulement pendant un centrage lancé par Planitario ; on ne garde qu'une référence à la dernière image
            if (armed && e?.RenderedImage != null) lastImage = e.RenderedImage;
        }

        public static void Clear() {
            Current = null;
            Changed?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>
        /// Traite la dernière image reçue : astrométrie (pour l'orientation exacte du capteur), étirement, réduction.
        /// Renvoie un message d'erreur, ou null si l'incrustation est prête.
        /// </summary>
        public static async Task<string> ProcessLastAsync(Vec3 hintJ2000, double targetRotationDeg) {
            armed = false;
            var img = lastImage;
            lastImage = null;
            if (img?.RawImageData == null) return "aucune image de la caméra reçue pendant le centrage";
            if (solverFactory == null || profile == null) return "astrométrie indisponible";

            return await BuildAsync(img.RawImageData, img, hintJ2000, targetRotationDeg, null);
        }

        /// <summary>
        /// Prend une pose avec les réglages d'astrométrie du profil (durée, filtre, binning), la résout et l'incruste.
        /// Sert à « Ajuster la caméra ». Renvoie un message d'erreur, ou null si l'incrustation est prête.
        /// </summary>
        public static async Task<string> CaptureAndSolveAsync(Vec3? hintJ2000, double targetRotationDeg, CancellationToken token) {
            if (imaging == null || solverFactory == null || profile == null) return "prise de vue ou astrométrie indisponible";
            var ps = profile.ActiveProfile.PlateSolveSettings;
            var seq = new CaptureSequence(ps.ExposureTime, CaptureSequence.ImageTypes.SNAPSHOT, ps.Filter,
                                          new BinningMode(ps.Binning, ps.Binning), 1);
            IRenderedImage img;
            try {
                img = await imaging.CaptureAndPrepareImage(seq, new PrepareImageParameters(detectStars: false), token, null);
            } catch (OperationCanceledException) {
                throw;
            } catch (Exception ex) {
                return $"pose impossible : {ex.Message}";
            }
            token.ThrowIfCancellationRequested();
            if (img?.RawImageData == null) return "aucune image reçue de la caméra";
            return await BuildAsync(img.RawImageData, img, hintJ2000, targetRotationDeg, null);
        }

        /// <summary>
        /// Charge un fichier (FITS, XISF, TIFF…), le résout par astrométrie et l'incruste dans la carte.
        /// Les coordonnées, la focale et la taille des pixels de l'en-tête servent d'indices ; sans coordonnées,
        /// l'astrométrie est faite en aveugle (plus lente).
        /// </summary>
        public static async Task<string> LoadFileAsync(string path) {
            if (imageDataFactory == null || solverFactory == null || profile == null) return "lecture des fichiers ou astrométrie indisponible";
            try {
                var p = profile.ActiveProfile;
                var data = await imageDataFactory.CreateFromFile(path, (int)p.CameraSettings.BitDepth, false, p.CameraSettings.RawConverter);
                if (data == null) return "fichier illisible";
                IRenderedImage rendered = data.RenderImage();
                var sensor = data.MetaData?.Camera?.SensorType ?? SensorType.Monochrome;
                if (sensor != SensorType.Monochrome) rendered = rendered.Debayer(bayerPattern: sensor);

                Vec3? hint = null;
                var hc = data.MetaData?.Telescope?.Coordinates ?? data.MetaData?.Target?.Coordinates;
                if (hc != null) {
                    var j = hc.Transform(Epoch.J2000);
                    if (!(Math.Abs(j.RADegrees) < 1e-9 && Math.Abs(j.Dec) < 1e-9)) hint = Vec3.FromSpherical(j.RADegrees * SkyMath.Deg, j.Dec * SkyMath.Deg);
                }
                return await BuildAsync(data, rendered, hint, double.NaN, Path.GetFileName(path));
            } catch (Exception ex) {
                Logger.Error($"Planitario : fichier {path} : {ex.Message}");
                return ex.Message;
            }
        }

        /// <summary>Résultat d'une astrométrie seule (sans incrustation).</summary>
        public sealed class SolveOutcome {
            public Vec3 CenterJ2000;
            public double PositionAngleDeg, WidthDeg, HeightDeg, PixScaleArcsec;
            public bool Flipped;
        }

        /// <summary>
        /// Résout un fichier image (par exemple l'image de guidage enregistrée par PHD2) sans l'incruster.
        /// L'échelle connue (secondes d'arc par pixel) est passée au solveur par une focale fictive de 1000 mm.
        /// </summary>
        public static async Task<(SolveOutcome result, string error)> SolveFileAsync(string path, double arcsecPerPixel, Vec3? hintJ2000, CancellationToken token) {
            if (imageDataFactory == null || solverFactory == null || profile == null) return (null, "astrométrie indisponible");
            IImageData data;
            try {
                data = await imageDataFactory.CreateFromFile(path, 16, false, profile.ActiveProfile.CameraSettings.RawConverter);
            } catch (Exception ex) {
                return (null, $"image de guidage illisible : {ex.Message}");
            }
            if (data == null) return (null, "image de guidage illisible");
            return await SolveDataAsync(data, arcsecPerPixel, hintJ2000, token);
        }

        /// <summary>Même chose à partir des pixels bruts (image transmise par Internal Guider).</summary>
        public static async Task<(SolveOutcome result, string error)> SolveRawAsync(ushort[] pixels, int width, int height, int bitDepth,
                                                                                double arcsecPerPixel, Vec3? hintJ2000, CancellationToken token) {
            if (imageDataFactory == null || solverFactory == null || profile == null) return (null, "astrométrie indisponible");
            var data = imageDataFactory.CreateBaseImageData(pixels, width, height, bitDepth, false, new NINA.Image.ImageData.ImageMetaData());
            return await SolveDataAsync(data, arcsecPerPixel, hintJ2000, token);
        }

        private static async Task<(SolveOutcome result, string error)> SolveDataAsync(IImageData data, double arcsecPerPixel, Vec3? hintJ2000, CancellationToken token) {
            try {
                var p = profile.ActiveProfile;
                const double focal = 1000;
                var parameter = new PlateSolveParameter {
                    FocalLength = focal,
                    PixelSize = arcsecPerPixel * focal / 206.265,
                    Binning = 1,
                    Coordinates = hintJ2000.HasValue
                        ? new Coordinates(hintJ2000.Value.Lon / SkyMath.Deg, hintJ2000.Value.Lat / SkyMath.Deg, Epoch.J2000, Coordinates.RAType.Degrees)
                        : null,
                    SearchRadius = Math.Max(p.PlateSolveSettings.SearchRadius, 10),
                    Regions = p.PlateSolveSettings.Regions,
                    DownSampleFactor = 0,
                    MaxObjects = p.PlateSolveSettings.MaxObjects,
                    BlindFailoverEnabled = true,
                    DisableNotifications = true
                };
                var solver = solverFactory.GetImageSolver(solverFactory.GetPlateSolver(p.PlateSolveSettings), solverFactory.GetBlindSolver(p.PlateSolveSettings));
                PlateSolveResult r;
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                    cts.CancelAfter(TimeSpan.FromMinutes(3));
                    r = await solver.Solve(data, parameter, null, cts.Token);
                }
                if (r == null || !r.Success || r.Coordinates == null) return (null, "astrométrie de l'image de guidage impossible (trop peu d'étoiles ? allonge la pose de guidage)");
                var c = r.Coordinates.Transform(Epoch.J2000);
                int w = data.Properties.Width, h = data.Properties.Height;
                Logger.Info($"Planitario : image de guidage résolue, orientation {r.PositionAngle:0.0}°, échelle {r.Pixscale:0.00}\"/px");
                return (new SolveOutcome {
                    CenterJ2000 = Vec3.FromSpherical(c.RADegrees * SkyMath.Deg, c.Dec * SkyMath.Deg),
                    PositionAngleDeg = r.PositionAngle,
                    WidthDeg = r.Pixscale * w / 3600.0,
                    HeightDeg = r.Pixscale * h / 3600.0,
                    PixScaleArcsec = r.Pixscale,
                    Flipped = r.Flipped
                }, null);
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                throw;
            } catch (Exception ex) {
                Logger.Error($"Planitario : astrométrie de l'image de guidage : {ex.Message}");
                return (null, ex.Message);
            }
        }

        /// <summary>Astrométrie, étirement, réduction : prépare l'incrustation. Renvoie un message d'erreur ou null.</summary>
        private static async Task<string> BuildAsync(IImageData data, IRenderedImage img, Vec3? hintJ2000, double targetRotationDeg, string fileName) {
            try {
                var p = profile.ActiveProfile;
                var meta = data.MetaData;

                // 1. Astrométrie : centre, orientation et échelle de l'image (en-tête d'abord, profil sinon)
                double pixel = meta?.Camera != null && !double.IsNaN(meta.Camera.PixelSize) && meta.Camera.PixelSize > 0
                    ? meta.Camera.PixelSize : p.CameraSettings.PixelSize;
                double focal = meta?.Telescope != null && !double.IsNaN(meta.Telescope.FocalLength) && meta.Telescope.FocalLength > 0
                    ? meta.Telescope.FocalLength : p.TelescopeSettings.FocalLength;
                int binning = Math.Max(1, meta?.Camera?.BinX ?? 1);
                var parameter = new PlateSolveParameter {
                    FocalLength = focal,
                    PixelSize = pixel,
                    Binning = binning,
                    Coordinates = hintJ2000.HasValue
                        ? new Coordinates(hintJ2000.Value.Lon / SkyMath.Deg, hintJ2000.Value.Lat / SkyMath.Deg, Epoch.J2000, Coordinates.RAType.Degrees)
                        : null,
                    SearchRadius = p.PlateSolveSettings.SearchRadius,
                    Regions = p.PlateSolveSettings.Regions,
                    DownSampleFactor = p.PlateSolveSettings.DownSampleFactor,
                    MaxObjects = p.PlateSolveSettings.MaxObjects,
                    BlindFailoverEnabled = true,
                    DisableNotifications = true
                };
                var plateSolver = solverFactory.GetPlateSolver(p.PlateSolveSettings);
                var blindSolver = solverFactory.GetBlindSolver(p.PlateSolveSettings);
                var solver = solverFactory.GetImageSolver(plateSolver, blindSolver);
                PlateSolveResult result;
                using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(hintJ2000.HasValue ? 2 : 5))) {
                    result = await solver.Solve(data, parameter, null, cts.Token);
                }
                if (result == null || !result.Success || result.Coordinates == null) return "astrométrie impossible";

                // 2. Image affichable : étirée comme dans NINA, réduite à 1600 pixels au plus
                var stretched = await img.Stretch(p.ImageSettings.AutoStretchFactor, p.ImageSettings.BlackClipping, p.ImageSettings.UnlinkedStretch);
                var bitmap = Shrink(stretched?.Image ?? img.Image, 1600);
                if (bitmap == null) return "image illisible";

                var c = result.Coordinates.Transform(Epoch.J2000);
                int w = data.Properties.Width, h = data.Properties.Height;
                Current = new CameraShot {
                    Image = bitmap,
                    CenterJ2000 = Vec3.FromSpherical(c.RADegrees * SkyMath.Deg, c.Dec * SkyMath.Deg),
                    PositionAngleDeg = result.PositionAngle,
                    WidthDeg = result.Pixscale * w / 3600.0,
                    HeightDeg = result.Pixscale * h / 3600.0,
                    Flipped = result.Flipped,
                    TargetRotationDeg = double.IsNaN(targetRotationDeg) ? result.PositionAngle : targetRotationDeg,
                    TakenLocal = DateTime.Now,
                    FileName = fileName
                };
                Logger.Info($"Planitario : image incrustée{(fileName != null ? " (" + fileName + ")" : "")}, orientation {result.PositionAngle:0.0}°, échelle {result.Pixscale:0.00}\"/px");
                Changed?.Invoke(null, EventArgs.Empty);
                return null;
            } catch (Exception ex) {
                Logger.Error($"Planitario : incrustation impossible : {ex.Message}");
                return ex.Message;
            }
        }

        /// <summary>Copie figée, en couleurs 32 bits, réduite pour ne pas encombrer la mémoire.</summary>
        private static BitmapSource Shrink(BitmapSource source, int maxSide) {
            if (source == null) return null;
            BitmapSource Build(BitmapSource src) {
                double scale = Math.Min(1.0, (double)maxSide / Math.Max(src.PixelWidth, src.PixelHeight));
                BitmapSource s = scale < 1 ? new TransformedBitmap(src, new ScaleTransform(scale, scale)) : src;
                var conv = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0);
                var wb = new WriteableBitmap(conv);
                wb.Freeze();
                return wb;
            }
            // L'image de NINA peut appartenir au fil de l'interface : on la convertit là où elle est accessible
            if (source.IsFrozen || source.CheckAccess()) return Build(source);
            return source.Dispatcher.Invoke(() => Build(source));
        }
    }
}
