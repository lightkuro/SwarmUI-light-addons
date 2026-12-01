using SwarmUI.Core;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace Lightkuro.Extensions;

/// <summary>Adds a toggleable parameter group that sets the output resolution from the input image on every generation.</summary>
public class MatchInputResolutionExtension : Extension
{
    /// <summary>Mode value: use the input image's own pixel size.</summary>
    public const string ModeImageResolution = "Image Resolution";

    /// <summary>Mode value: use the input image's shape at the model's normal pixel count.</summary>
    public const string ModeImageAspectModelSize = "Image Aspect, Model Size";

    /// <summary>Pixel count of one megapixel as used by <see cref="MaxMegapixels"/> (1024x1024).</summary>
    public const double PixelsPerMegapixel = 1024 * 1024;

    /// <summary>Side length assumed for the model when neither the model nor the user gives one.</summary>
    public const int FallbackModelSide = 1024;

    /// <summary>Smallest and largest side the core Width/Height parameters accept.</summary>
    public const int MinSide = 64, MaxSide = 16384;

    /// <summary>Group holding this extension's controls. The feature is active only while the group is enabled.</summary>
    public static T2IParamGroup MatchGroup;

    /// <summary>How the output resolution is derived from the input image. Its presence activates the feature.</summary>
    public static T2IRegisteredParam<string> MatchMode;

    /// <summary>Upper limit on the output pixel count in <see cref="ModeImageResolution"/> mode.</summary>
    public static T2IRegisteredParam<double> MaxMegapixels;

    /// <inheritdoc/>
    public override void OnInit()
    {
        MatchGroup = new("Match Input Resolution", Toggles: true, Open: false, OrderPriority: -4.9,
            Description: "Automatically sets the output resolution from the input image each time you generate.\nUses the Init Image, or the first Prompt Image if there is no Init Image.\nDoes nothing when there is no input image, or when Raw Resolution is set.");
        MatchMode = T2IParamTypes.Register<string>(new("Match Resolution Mode", "How to choose the output resolution from the input image.\n'Image Resolution' uses the image's own pixel size, scaled down if it is above the Max Megapixels limit.\n'Image Aspect, Model Size' keeps the image's shape but uses the model's normal pixel count (or your Side Length, if enabled).\nBoth are rounded to a size the model accepts.",
            ModeImageResolution, GetValues: _ => [ModeImageResolution, ModeImageAspectModelSize], Group: MatchGroup, OrderPriority: 1, ChangeWeight: 1
            ));
        MaxMegapixels = T2IParamTypes.Register<double>(new("Match Resolution Max Megapixels", "Only used by 'Image Resolution' mode.\nInput images larger than this are scaled down to fit, keeping their shape. This stops a large photo from becoming a huge generation.\n1 megapixel is 1024x1024, 4 is 2048x2048.",
            "4", Min: 0.25, Max: 64, Step: 0.25, ViewMax: 8, ViewType: ParamViewType.SLIDER, Group: MatchGroup, OrderPriority: 2, Examples: ["1", "2", "4", "8"]
            ));
        T2IParamInput.SpecialParameterHandlers.Add(ApplyMatch);
    }

    /// <summary>Parameter handler: when the group is enabled and an input image is present, overrides the request's resolution to match that image.</summary>
    public static void ApplyMatch(T2IParamInput input)
    {
        if (!input.TryGet(MatchMode, out string mode))
        {
            return;
        }
        if (input.TryGet(T2IParamTypes.RawResolution, out string _))
        {
            return;
        }
        Image source = FindSourceImage(input);
        if (source is null)
        {
            return;
        }
        int sourceWidth, sourceHeight;
        try
        {
            (sourceWidth, sourceHeight) = source.GetResolution();
        }
        catch (Exception ex)
        {
            Logs.Warning($"Match Input Resolution: could not read the input image size, leaving the resolution unchanged: {ex.Message}");
            return;
        }
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            return;
        }
        T2IModel model = input.Get(T2IParamTypes.Model, null);
        int precision = model?.ModelClass?.CompatClass?.ResolutionPrecision ?? 16;
        int width, height;
        if (mode == ModeImageAspectModelSize)
        {
            double pixels = ModelPixelCount(input, model);
            (width, height) = FitToPixelCount(sourceWidth, sourceHeight, pixels, precision);
        }
        else
        {
            double maxPixels = input.Get(MaxMegapixels, 4) * PixelsPerMegapixel;
            (width, height) = FitToMaxPixels(sourceWidth, sourceHeight, maxPixels, precision);
        }
        Logs.Debug($"Match Input Resolution: input image is {sourceWidth}x{sourceHeight}, mode '{mode}', generating at {width}x{height}.");
        input.Set(T2IParamTypes.AspectRatio, "Custom");
        input.Set(T2IParamTypes.Width, width);
        input.Set(T2IParamTypes.Height, height);
        input.Remove(T2IParamTypes.AltResolutionHeightMult);
    }

    /// <summary>Returns the image the output should match: the Init Image, else the first Prompt Image, else null. Non-image media (eg video) is skipped.</summary>
    public static Image FindSourceImage(T2IParamInput input)
    {
        if (input.TryGet(T2IParamTypes.InitImage, out Image initImage) && IsStillImage(initImage))
        {
            return initImage;
        }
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

    /// <summary>Keeps the source resolution, scaling it down (preserving shape) only if it has more than <paramref name="maxPixels"/> pixels.</summary>
    public static (int, int) FitToMaxPixels(int sourceWidth, int sourceHeight, double maxPixels, int precision)
    {
        double sourcePixels = (double)sourceWidth * sourceHeight;
        double scale = sourcePixels > maxPixels ? Math.Sqrt(maxPixels / sourcePixels) : 1;
        return (RoundSide(sourceWidth * scale, precision), RoundSide(sourceHeight * scale, precision));
    }

    /// <summary>Gets a resolution with the source's shape and approximately <paramref name="pixels"/> pixels.</summary>
    public static (int, int) FitToPixelCount(int sourceWidth, int sourceHeight, double pixels, int precision)
    {
        double scale = Math.Sqrt(pixels / ((double)sourceWidth * sourceHeight));
        return (RoundSide(sourceWidth * scale, precision), RoundSide(sourceHeight * scale, precision));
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
