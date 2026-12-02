# SwarmUI-light-addons

A SwarmUI extension that fits the output resolution and the input image to each other automatically, every time you generate.

It runs on the server, so it works the same from the classic SwarmUI page, from alternative frontends such as AhaSwarm, and from the API. It was written for phone use, where setting a custom width and height by hand for each input image is awkward.

## What it does

It adds a parameter group called **Match Input Resolution**. While the group is enabled, each generation does two things:

1. **Chooses the output size** according to the mode you pick, either from the input image or from your own Resolution settings.
2. **Crops and scales the input image to exactly that size** before it goes to the generator. The crop is taken from the center. Without this, SwarmUI stretches the image to fit, which distorts it whenever the shapes differ.

The input image is the Init Image. If there is no Init Image, the first Prompt Image is used (this covers edit models that take the image through the prompt). A Mask Image gets the same crop as the Init Image, so it stays lined up.

With no input image, or with the group disabled, nothing changes.

| Parameter | What it does |
|---|---|
| Match Resolution Mode | How the output size is chosen. See the modes below. |
| Match Resolution Max Megapixels | Only for `Image Resolution`. Larger images are scaled down to fit, keeping their shape, so a phone photo does not become a huge generation. 1 megapixel is 1024x1024; the default of 4 is 2048x2048. |
| Match Resolution Max Side Length | Optional, with its own switch. Limits the longer side of the output to this many pixels, in any mode. A larger output is scaled down to it, keeping its shape; a smaller one is left alone. Adjusts in 16-pixel steps. |

| Mode | Output size | What happens to the input image |
|---|---|---|
| `Image Resolution` (default) | The image's own pixel size, limited by Max Megapixels | Scaled only |
| `Image Aspect, Model Size` | The image's shape at the model's normal pixel count, or your Side Length if that is enabled | Scaled only |
| `Set Resolution, Crop Image` | Your own Resolution settings | Cropped to that shape, then scaled |

Sizes, including the Max Side Length you set, are rounded to a multiple the model accepts: 16 pixels for most models, 32 or 64 for some. In the first two modes this can trim a few pixels off the image's edges.

Examples, all with a 4032x3024 phone photo as the input:

| Mode | Settings | Output |
|---|---|---|
| Image Resolution | defaults | 2368x1776 (limited to 4 megapixels) |
| Image Resolution | Max Side Length 1280 | 1280x960 |
| Image Aspect, Model Size | 1024x1024 model | 1184x880 |
| Set Resolution, Crop Image | Resolution 1024x1024 | 1024x1024, from the central 3024x3024 of the photo |
| Set Resolution, Crop Image | Resolution 1024x1024, Max Side Length 512 | 512x512, same crop |

## Install

1. On the machine running SwarmUI, clone this repository into the extensions folder:
   ```sh
   cd SwarmUI/src/Extensions
   git clone https://github.com/lightkuro/SwarmUI-light-addons
   ```
2. Restart SwarmUI. It compiles the extension on startup.

There are no extra dependencies, no Comfy node packs, and no network connections.

## Use

1. Open the parameters panel and find **Match Input Resolution**, just below Init Image.
2. Switch the group on and pick a mode.
3. Add an Init Image (or a Prompt Image) and generate.

The group can be saved in a preset like any other parameter. The image's metadata records the width and height that were actually used.

To use a different shape from the image, for example a tall 9:16 output from a wide photo, set that shape under Resolution and pick `Set Resolution, Crop Image`.

## Limits

- The crop is always taken from the center; there is no control to move it.
- Only the first Prompt Image is fitted; any others are left as they are.
- Raw Resolution (the advanced override used by grids) takes priority; if it is set, the size is left alone and the input image is cropped to it.
- Video and animated inputs are ignored; only still images are handled.
- `Image Aspect, Model Size` assumes 1024x1024 when the model does not report a standard resolution and Side Length is off.

## Update or remove

- Update without typing anything: open the Server page, press **Check For Updates**, then **Update and Restart Server**. This works from the classic page and from AhaSwarm, and updates every installed extension that has something new.
- Update by hand: `git pull` in `SwarmUI/src/Extensions/SwarmUI-light-addons`, then restart SwarmUI.
- Remove: delete that folder and restart SwarmUI.
