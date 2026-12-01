using ImageMagick;
using SwarmUI.Core;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;
using System.Runtime.CompilerServices;

namespace Lightkuro.Extensions;

/// <summary>Adds a toggleable parameter group that sizes the output from the input image, and crops and scales the input image to the output size, on every generation.</summary>
public class MatchInputResolutionExtension : Extension
{
    /// <summary>Mode value: use the input image's own pixel size.</summary>
    public const string ModeImageResolution = "Image Resolution";

    /// <summary>Mode value: use the input image's shape at the model's normal pixel count.</summary>
    public const string ModeImageAspectModelSize = "Image Aspect, Model Size";

    /// <summary>Mode value: keep the user's Resolution settings and crop the input image to that shape.</summary>
    public const string ModeSetResolutionCropImage = "Set Resolution, Crop Image";

    /// <summary>Pixel count of one megapixel as used by <see cref="MaxMegapixels"/> (1024x1024).</summary>
    public const double PixelsPerMegapixel = 1024 * 1024;

    /// <summary>Side length assumed for the model when neither the model nor the user gives one.</summary>
    public const int FallbackModelSide = 1024;

    /// <summary>Smallest and largest side the core Width/Height parameters accept.</summary>
    public const int MinSide = 64, MaxSide = 16384;

    /// <summary>Group holding this extension's controls. The feature is active only while the group is enabled.</summary>
    public static T2IParamGroup MatchGroup;

    /// <summary>How the output resolution is chosen. Its presence activates the feature.</summary>
    public static T2IRegisteredParam<string> MatchMode;

    /// <summary>Upper limit on the output pixel count in <see cref="ModeImageResolution"/> mode.</summary>
    public static T2IRegisteredParam<double> MaxMegapixels;

    /// <summary>Optional limit, in pixels, on the longer side of the output. Reduces the resolution while keeping its shape.</summary>
    public static T2IRegisteredParam<int> MaxSideLength;

    /// <summary>What a processed input image was sized from, so that running the handler again on the same request gives the same result.</summary>
    /// <param name="SourceWidth">Width of the original input image.</param>
    /// <param name="SourceHeight">Height of the original input image.</param>
    /// <param name="BaseWidth">The request's width before this extension changed it.</param>
    /// <param name="BaseHeight">The request's height before this extension changed it.</param>
    /// <param name="OutWidth">The output width this extension chose.</param>
    /// <param name="OutHeight">The output height this extension chose.</param>
    public record class ProcessedInfo(int SourceWidth, int SourceHeight, int BaseWidth, int BaseHeight, int OutWidth, int OutHeight);

    /// <summary>Input images this extension has already sized, mapped to what they were sized from. Entries vanish with their image.</summary>
    public static ConditionalWeakTable<Image, ProcessedInfo> Processed = new();

    /// <inheritdoc/>
    public override void OnInit()
    {
        MatchGroup = new("Match Input Resolution", Toggles: true, Open: false, OrderPriority: -4.9,
            Description: "Automatically fits the output resolution and the input image to each other every time you generate.\nThe input image is cropped (from the center) and scaled to exactly the output size, instead of being stretched.\nUses the Init Image, or the first Prompt Image if there is no Init Image.\nDoes nothing when there is no input image.");
        MatchMode = T2IParamTypes.Register<string>(new("Match Resolution Mode", "How to choose the output resolution.\n'Image Resolution' uses the input image's own pixel size, scaled down if it is above the Max Megapixels limit.\n'Image Aspect, Model Size' keeps the image's shape but uses the model's normal pixel count (or your Side Length, if enabled).\n'Set Resolution, Crop Image' keeps your own Resolution settings and crops the image to that shape.\nSizes are rounded to one the model accepts.",
            ModeImageResolution, GetValues: _ => [ModeImageResolution, ModeImageAspectModelSize, ModeSetResolutionCropImage], Group: MatchGroup, OrderPriority: 1, ChangeWeight: 1
            ));
        MaxMegapixels = T2IParamTypes.Register<double>(new("Match Resolution Max Megapixels", "Only used by 'Image Resolution' mode.\nInput images larger than this are scaled down to fit, keeping their shape. This stops a large photo from becoming a huge generation.\n1 megapixel is 1024x1024, 4 is 2048x2048.",
            "4", Min: 0.25, Max: 64, Step: 0.25, ViewMax: 8, ViewType: ParamViewType.SLIDER, Group: MatchGroup, OrderPriority: 2, Examples: ["1", "2", "4", "8"]
            ));
        MaxSideLength = T2IParamTypes.Register<int>(new("Match Resolution Max Side Length", "When enabled, limits the longer side of the output to this many pixels, in every mode.\nA larger output is scaled down to it, keeping its shape. A smaller output is left alone.\nAdjusts in steps of 16 pixels. The value is rounded to a size the model accepts (a multiple of 16, 32 or 64 depending on the model).",
            "1024", Toggleable: true, Min: 64, ViewMin: 256, Max: 16384, ViewMax: 4096, Step: 16, ViewType: ParamViewType.POT_SLIDER, Group: MatchGroup, OrderPriority: 3, Examples: ["512", "768", "1024", "1536", "2048"]
            ));
        T2IParamInput.SpecialParameterHandlers.Add(ApplyMatch);
    }

    /// <summary>Parameter handler: when the group is enabled and an input image is present, sets the request's resolution per the mode, and crops and scales the input image to it.</summary>
    public static void ApplyMatch(T2IParamInput input)
    {
        if (!input.TryGet(MatchMode, out string mode))
        {
            return;
        }
        bool isInitImage = input.TryGet(T2IParamTypes.InitImage, out Image initImage) && IsStillImage(initImage);
        Image source = isInitImage ? initImage : FirstStillPromptImage(input);
        if (source is null)
        {
            return;
        }
        int actualWidth, actualHeight;
        try
        {
            (actualWidth, actualHeight) = source.GetResolution();
        }
        catch (Exception ex)
        {
            Logs.Warning($"Match Input Resolution: could not read the input image size, leaving the request unchanged: {ex.Message}");
            return;
        }
        if (actualWidth <= 0 || actualHeight <= 0)
        {
            return;
        }
        int sourceWidth = actualWidth, sourceHeight = actualHeight;
        int baseWidth = input.GetImageWidth(), baseHeight = input.GetImageHeight();
        if (Processed.TryGetValue(source, out ProcessedInfo prior) && prior.OutWidth == baseWidth && prior.OutHeight == baseHeight)
        {
            // This request was already handled (the handler list can run more than once), so size from the original values rather than from our own output.
            (sourceWidth, sourceHeight, baseWidth, baseHeight) = (prior.SourceWidth, prior.SourceHeight, prior.BaseWidth, prior.BaseHeight);
        }
        int width = baseWidth, height = baseHeight;
        bool rawResolution = input.TryGet(T2IParamTypes.RawResolution, out string _);
        if (!rawResolution)
        {
            T2IModel model = input.Get(T2IParamTypes.Model, null);
            int precision = model?.ModelClass?.CompatClass?.ResolutionPrecision ?? 16;
            double targetWidth = baseWidth, targetHeight = baseHeight;
            if (mode == ModeImageAspectModelSize)
            {
                (targetWidth, targetHeight) = FitToPixelCount(sourceWidth, sourceHeight, ModelPixelCount(input, model));
            }
            else if (mode != ModeSetResolutionCropImage)
            {
                double maxPixels = input.Get(MaxMegapixels, 4) * PixelsPerMegapixel;
                (targetWidth, targetHeight) = FitToMaxPixels(sourceWidth, sourceHeight, maxPixels);
            }
            if (input.TryGet(MaxSideLength, out int maxSide))
            {
                (targetWidth, targetHeight) = LimitLongSide(targetWidth, targetHeight, maxSide);
            }
            (width, height) = (RoundSide(targetWidth, precision), RoundSide(targetHeight, precision));
        }
        Image fitted;
        try
        {
            fitted = CropAndScale(source, width, height);
            if (isInitImage)
            {
                input.Set(T2IParamTypes.InitImage, fitted);
                if (input.TryGet(T2IParamTypes.MaskImage, out Image mask) && IsStillImage(mask))
                {
                    input.Set(T2IParamTypes.MaskImage, CropAndScale(mask, width, height));
                }
            }
            else if (!ReferenceEquals(fitted, source))
            {
                List<Image> promptImages = [.. input.Get(T2IParamTypes.PromptImages, [])];
                promptImages[promptImages.IndexOf(source)] = fitted;
                input.Set(T2IParamTypes.PromptImages, promptImages);
            }
        }
        catch (Exception ex)
        {
            Logs.Warning($"Match Input Resolution: could not crop the input image, leaving the request unchanged: {ex.Message}");
            return;
        }
        Processed.AddOrUpdate(fitted, new ProcessedInfo(sourceWidth, sourceHeight, baseWidth, baseHeight, width, height));
        Logs.Debug($"Match Input Resolution: mode '{mode}', input image {actualWidth}x{actualHeight} {(ReferenceEquals(fitted, source) ? "already fits" : "cropped and scaled to fit")}, generating at {width}x{height}.");
        if (rawResolution)
        {
            return;
        }
        input.Set(T2IParamTypes.AspectRatio, "Custom");
        input.Set(T2IParamTypes.Width, width);
        input.Set(T2IParamTypes.Height, height);
        input.Remove(T2IParamTypes.AltResolutionHeightMult);
    }

    /// <summary>Returns the first Prompt Image that is a still image, or null if there is none.</summary>
    public static Image FirstStillPromptImage(T2IParamInput input)
    {
        if (input.TryGet(T2IParamTypes.PromptImages, out List<Image> promptImages) && promptImages is not null)
        {
            return promptImages.FirstOrDefault(IsStillImage);
        }
        return null;
    }

    /// <summary>Whether the given media is an image whose resolution can be read.</summary>
    public static bool IsStillImage(Image image)
    {
        return image is not null && image.Type?.MetaType == MediaMetaType.Image;
    }

    /// <summary>Returns the image at exactly the given size: cropped from the center to the target shape, then scaled. Returns the same object if it is already that size.</summary>
    public static Image CropAndScale(Image image, int width, int height)
    {
        IMagickImage<ushort> original = image.ToMagick;
        int originalWidth = (int)original.Width, originalHeight = (int)original.Height;
        if (originalWidth == width && originalHeight == height)
        {
            return image;
        }
        (int cropX, int cropY, int cropWidth, int cropHeight) = CenterCropRegion(originalWidth, originalHeight, width, height);
        using IMagickImage<ushort> copy = original.Clone();
        if (cropWidth != originalWidth || cropHeight != originalHeight)
        {
            copy.Crop(new MagickGeometry(cropX, cropY, (uint)cropWidth, (uint)cropHeight));
            copy.ResetPage();
        }
        copy.Resize(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true });
        copy.ResetPage();
        return new Image(ImageFile.MagickImageToPngBytes(copy), MediaType.ImagePng);
    }

    /// <summary>Gets the largest centered region (x, y, width, height) of a source that has the shape of the target size.</summary>
    public static (int, int, int, int) CenterCropRegion(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        int cropWidth = sourceWidth, cropHeight = sourceHeight;
        if ((long)sourceWidth * targetHeight > (long)sourceHeight * targetWidth)
        {
            cropWidth = Math.Clamp((int)Math.Round((double)sourceHeight * targetWidth / targetHeight), 1, sourceWidth);
        }
        else
        {
            cropHeight = Math.Clamp((int)Math.Round((double)sourceWidth * targetHeight / targetWidth), 1, sourceHeight);
        }
        return ((sourceWidth - cropWidth) / 2, (sourceHeight - cropHeight) / 2, cropWidth, cropHeight);
    }

    /// <summary>Gets the pixel count 'Image Aspect, Model Size' should target: the user's Side Length if enabled, else the model's standard resolution, else a 1024x1024 fallback.</summary>
    public static double ModelPixelCount(T2IParamInput input, T2IModel model)
    {
        if (input.TryGet(T2IParamTypes.SideLength, out int sideLength) && sideLength > 0)
        {
            return (double)sideLength * sideLength;
        }
        int standardWidth = model is null ? 0 : model.StandardWidth > 0 ? model.StandardWidth : model.ModelClass?.StandardWidth ?? 0;
        int standardHeight = model is null ? 0 : model.StandardHeight > 0 ? model.StandardHeight : model.ModelClass?.StandardHeight ?? 0;
        if (standardWidth <= 0 || standardHeight <= 0)
        {
            return (double)FallbackModelSide * FallbackModelSide;
        }
        return (double)standardWidth * standardHeight;
    }

    /// <summary>Keeps the source resolution, scaling it down (preserving shape) only if it has more than <paramref name="maxPixels"/> pixels. The result is not yet rounded.</summary>
    public static (double, double) FitToMaxPixels(double sourceWidth, double sourceHeight, double maxPixels)
    {
        double sourcePixels = sourceWidth * sourceHeight;
        double scale = sourcePixels > maxPixels ? Math.Sqrt(maxPixels / sourcePixels) : 1;
        return (sourceWidth * scale, sourceHeight * scale);
    }

    /// <summary>Gets a resolution with the source's shape and <paramref name="pixels"/> pixels. The result is not yet rounded.</summary>
    public static (double, double) FitToPixelCount(double sourceWidth, double sourceHeight, double pixels)
    {
        double scale = Math.Sqrt(pixels / (sourceWidth * sourceHeight));
        return (sourceWidth * scale, sourceHeight * scale);
    }

    /// <summary>Scales a resolution down (preserving shape) so its longer side is at most <paramref name="maxSide"/>. A resolution already within the limit is returned unchanged.</summary>
    public static (double, double) LimitLongSide(double width, double height, int maxSide)
    {
        double longSide = Math.Max(width, height);
        if (maxSide <= 0 || longSide <= maxSide)
        {
            return (width, height);
        }
        double scale = maxSide / longSide;
        return (width * scale, height * scale);
    }

    /// <summary>Rounds a side length to the model's resolution precision, kept within the range the Width/Height parameters accept.</summary>
    public static int RoundSide(double side, int precision)
    {
        precision = Math.Max(1, precision);
        int rounded = (int)Utilities.RoundToPrecision(side, precision);
        int min = (int)Math.Ceiling(MinSide / (double)precision) * precision;
        int max = MaxSide / precision * precision;
        return Math.Clamp(rounded, min, max);
    }
}
