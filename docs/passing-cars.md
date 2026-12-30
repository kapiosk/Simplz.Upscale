# 360 video and passing cars

For recordings of cars that drive past, such as a rally or a classic car event. The web app joins the files of a 360
camera, finds every car, makes a short shot that follows each one, and blurs number plates while event number cards stay
readable. It does this itself, on the processor; the restoration PC is not needed.

Your recordings are never changed. Every result is a new video in your library, which nobody else sees until you share it.

## Join an Insta360 recording

The camera saves each lens in a file of its own, such as `VID_20260102_030405_00_001.insv` and `VID_20260102_030405_10_001.insv`.

1. Upload both files and keep their names.
2. Open either one and choose **Join into a 360 video**.

The result is an MP4 in which other players let you look around. The library itself shows it as a flat map.

- Each lens sees 187 degrees. Change it when edges do not meet, a few degrees at a time.
- The two pictures are not blended, so something that crosses the seam can look doubled.
- Joining takes longer than the recording, because it does not use a graphics card. A 360 video exported from the
  camera's own program works too.
- `.lrv` files are small previews of the same recordings. You do not need them.

A video that has the shape of a 360 video but is not marked as one offers **Add a copy marked as 360 video**.

## Make shots of passing cars

Open a recording, normal or 360, and choose **Find passing cars**. The camera should have stood still.

1. **Look for movement.** The app compares the whole recording with what is usually there.
2. **Show where the road is.** Drag a box over the road in the picture. Leave out people and trees. *Fine-tune* helps when
   people are found as cars or fast cars are missed.
3. **Choose the cars.** Untick what is not a car. Give shots of the same car the same name.
4. **Check the plates.** Every possible plate is shown as a picture; ticked means blurred. Look at all of them and watch
   the shots. The app guesses wrong now and then, mostly with narrow slivers and white plates seen from the side. After
   blurring, it searches each shot once more and shows what is still readable.
5. **Add to your library**, as one video for each car or one with all of them. When a car passes in
   several recordings, give it the same name in each and tick the others under *Also use the shots from*.

Nothing guarantees that every plate is found. Watch the results before you share them.

**Jobs** shows what is running and how far it is. You can come back at any time. Finding cars again keeps the names and choices of cars that were found before.

## Let Claude do it

With [Claude connected](web-app.md#claude-mcp) through a token that allows changes, ask for example "make shots of the cars
in my rally recording". Claude has a tool for every step above except uploading and removing. To choose the road, the cars and
the plates it looks at the pictures, so those, with number plates that are not blurred yet, go to Anthropic as part of your
conversation. Watch the shots yourself before you share them.

## Limits

- Shots are 3.4 seconds long, in 1920 × 1080.
- A car that crosses the left or right edge of a flat 360 picture is not followed across it.
- A plate that the app does not find cannot be marked by hand. Leave that car out.
- The time counts as processing minutes. The pictures and shots do not count as storage and are not backed up; the
  videos you add to the library are.

## Settings

`EDIT_THREADS` in `.env` limits how many processor threads this work uses. Empty means half of them.

Plates are found with `yolo-v9-s-608-license-plates-end2end.onnx` from
[open-image-models](https://github.com/ankandrew/open-image-models) (MIT licence). It is part of the container image and
runs on your server: no picture leaves it.
