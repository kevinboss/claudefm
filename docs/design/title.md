# The title

The stream carries no track information.
The current track name appears only in the now-playing panel in the top right corner of the video, where it scrolls past as a ticker.
`NowPlaying` reads the title from that panel.

Other streams have no such panel, so for them the box in the corner shows animated dots all the time.

## Reading the panel

Once a second, `MediaDecoder` cuts out the panel and hands a grey copy to `NowPlaying`, which works on its own thread, so reading the title never delays video.
The ticker is readable only in video at least 1280 pixels wide; smaller frames are skipped.

The panel uses one font in which every letter is equally wide (IBM Plex Mono).
`NowPlaying` compares each letter position with the letter shapes stored in `ticker.json` and takes the closest match.
The text scrolls without stopping, so each reading catches the letters at a different offset inside their positions.
A quick look at a few positions finds the best offset, and one full pass then reads all visible letters at that offset.

The font draws `0` and `O` almost the same, so a `0` next to a letter is read as `O`.

## Joining the readings

One reading shows only the part of a long title that is inside the panel.
The ticker is slow, so readings one second apart share most of their letters.
`NowPlaying` lines each new reading up with the text so far and lets the readings vote on every letter, so a single misread is outvoted.
When the text starts to repeat, one round of it is the title.

A short title that fits in the panel stands still for a moment before it scrolls.
When two readings in a row match and end in spaces, `NowPlaying` reports that title at once, without waiting for it to scroll through.

## Checking a known title

Once it has a title, `NowPlaying` only checks that the panel still shows it.
After three readings in a row that disagree, it starts a new search but keeps the old title on screen until the new one is known.
If the panel is gone for several readings in a row, the title is removed.

Most readings do not need to read letters at all.
`NowPlaying` first measures how bright each column of the text strip is.
The ticker keeps showing the same stretches of text, so this brightness pattern soon matches one it stored while the title was confirmed, and `NowPlaying` is done at once.
