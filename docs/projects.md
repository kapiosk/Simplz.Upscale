# Projects, clips and 360 viewing

Everything here runs in the web app's container. No graphics card or other program is needed. Originals never change:
every result is a new video in the library, which can be shared or downloaded like any other.

## Projects

Open Projects and start one, or press Select in the library, tick some videos and choose "Make a project". A video's own page can
also put it in a project.

- **Pieces** play after each other. Each has a beginning and end, a speed, a volume, and can dissolve from the one before it.
- **Layers** lie on top at a moment you choose: text, pictures or other videos, each with a place, size and fades.
- **Sounds** go under the pieces, each with its own volume and fades. Upload music to the library first.

Drag a block on the timeline to move it, and its ends to trim it. Tap it to change everything else. Split cuts a piece in two at
the current moment. Changes are saved by themselves, and Undo takes back the last thirty. Without JavaScript the same page
works as a form.

The preview is put together by your browser, so it can stutter where pieces meet. The finished video does not. A quick
draft is small and fast, for checking; the buttons say about how many minutes each quality costs.

Shapes: wide 16:9, classic 4:3, square, tall for phones, or 360. A 360 project takes 360 videos as pieces. In the other shapes, a
360 video becomes ordinary video that looks in the direction you choose.

## Clips

"Cut out a clip" on a video's page makes a new video from part of it. For 360 video, choose between:

- **360 clip**, up to 5760 × 2880 pixels. The file carries the mark by which YouTube, VLC and VR glasses recognise 360 video.
  YouTube needs some time after uploading before a video can be turned.
- **Ordinary video**, which looks one way and plays everywhere. Turn the player to the view you want, and copy it into the form.

For an Insta360 recording with two files (`VID_…_00_001.insv` and `VID_…_10_001.insv`), upload both. A clip can be cut straight
from them, without [joining the whole recording](passing-cars.md) first.

## Watching 360 video

The app's own player turns 360 video, also behind a share link.

| With | How |
| --- | --- |
| Computer | Drag, or use the arrow keys. The wheel changes the width of the view. |
| Phone | Drag and pinch, or press "Move phone" and turn it around you. |
| Google Cardboard | Press "Cardboard" on the phone, then put it in the viewer. |
| VR glasses | Open the site in the browser of the glasses and press "VR glasses". |

Browsers only allow the last three on an `https` address, so they do not work on `http://192.168.…`. If the phone asks whether
the site may use motion sensors, allow it.

## With Claude

With a token that allows changes, [Claude](web-app.md#claude-mcp) can do all of this. `upload_file` gives an address to send a file to,
`create_project` and `change_project` take the pieces and layers, `make_project_video` makes the video, and `cut_clip` cuts one. For example:
"Make a two-minute film of the 1987 videos with the song I uploaded, and a title at the start."
