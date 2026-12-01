# SwarmUI-Mobile

A SwarmUI extension that sets the output resolution from the input image automatically, every time you generate.

It runs on the server, so it works the same from the classic SwarmUI page, from alternative frontends such as AhaSwarm, and from the API. It was written for phone use, where setting a custom width and height by hand for each input image is awkward.

## What it does

It adds a parameter group called **Match Input Resolution**. While the group is enabled, each generation takes its width and height from the input image instead of from the Resolution settings.

- The input image is the Init Image. If there is no Init Image, the first Prompt Image is used (this covers edit models that take the image through the prompt).
- With no input image, the group does nothing and your normal Resolution settings apply.
- With the group disabled, nothing changes.

| Parameter | What it does |
|---|---|
| Match Resolution Mode | `Image Resolution` uses the image's own pixel size. `Image Aspect, Model Size` keeps the image's shape but uses the model's normal pixel count, or your Side Length if that is enabled. |
| Match Resolution Max Megapixels | Only for `Image Resolution`. Larger images are scaled down to fit, keeping their shape, so a phone photo does not become a huge generation. 1 megapixel is 1024x1024; the default of 4 is 2048x2048. |

Sizes are rounded to a multiple the model accepts (16 pixels for most models), so the result can differ from the input by a few pixels.

Examples with the defaults:

| Input image | Mode | Output |
|---|---|---|
| 1216x832 | Image Resolution | 1216x832 |
| 1000x700 | Image Resolution | 992x704 |
| 4032x3024 phone photo | Image Resolution | 2368x1776 (capped at 4 megapixels) |
| 4032x3024 phone photo | Image Aspect, Model Size (1024x1024 model) | 1184x880 |

## Install

1. On the machine running SwarmUI, clone this repository into the extensions folder:
   ```sh
   cd SwarmUI/src/Extensions
   git clone https://github.com/lightkuro/SwarmUI-Mobile
   ```
2. Restart SwarmUI. It compiles the extension on startup.

There are no extra dependencies, no Comfy node packs, and no network connections.

## Use

1. Open the parameters panel and find **Match Input Resolution**, just below Init Image.
2. Switch the group on and pick a mode.
3. Add an Init Image (or a Prompt Image) and generate.

The group can be saved in a preset like any other parameter. The image's metadata records the width and height that were actually used.

## Limits

- Raw Resolution (the advanced override used by grids) takes priority; if it is set, this extension leaves the size alone.
- Video inputs are ignored; only still images are measured.
- `Image Aspect, Model Size` assumes 1024x1024 when the model does not report a standard resolution and Side Length is off.

## Update or remove

- Update: `git pull` in `SwarmUI/src/Extensions/SwarmUI-Mobile`, or use Server → Extensions, then restart SwarmUI.
- Remove: delete that folder and restart SwarmUI.
