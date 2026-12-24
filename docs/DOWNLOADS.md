# Sable Downloads

In Sable 9.9.3, open **Settings → Plugins & modules → Sable Downloads**. Look under **Installed** if you used the Downloads preview before. Otherwise, look under **Included with Sable**. You can also find it at the top of the GitHub catalog even if the catalog is offline.

- Choose **Enable without downloading tools** to enable direct downloads without contacting the catalog. This skips downloading extra software. File transfers still require a connection to the file server.
- Choose **Install tools and enable** to add video support. Sable verifies existing tools before deciding whether to download them. To add tools later, select **Install video tools** in the module settings.
- Enablement is per vault. The tools are shared under the same Windows account. Use only material you have permission to download.

The signed Windows app includes Downloads. A separate ZIP cannot install this capability in 9.9.2. Upgrading from the earlier preview keeps the same module ID, saved entries, tray setting and device-protected queue. If the module is disabled, select **Enabled** and save the settings.

Under **New entry → Extras → Sable Downloads**, give the launcher a name and select **Save entry**, or use **Open Downloads** once. Choose what happens when you click the entry.

- **Open only** is the default for new entries and opens Downloads without reading the clipboard.
- **Choose first** checks the clipboard link and waits for you to choose settings and start the download.
- **Start now** starts a transfer after you click the saved entry. Choose **Video** for best available quality, **MP3**, or **Original audio**. The queue opens at the new job.

Entries save these choices without saving the clipboard link.

The two clipboard modes read one public link per click. Automatic downloads use your default folder. Plain HTTP still asks for confirmation. If the clipboard has no link or the site returns a web page, the link field highlights so you can paste another URL. An unfinished manual draft takes priority over clipboard input. Clear the link to start fresh.

You can also right-click the tray icon and choose **Sable Downloads**. If locked, unlock first. The tray remembers visibility after the first unlock with this build.

Double-click the link box to paste, or type or paste normally. **Check link** detects the source. The single status line shows progress and elapsed time. Supported videos and small HTTPS JPEG/PNG images can show a thumbnail. Other files use a file-type badge. Visiting settings preserves the link, preview, checksum, output choices and trim edits in memory. Locking Sable clears the draft.

Select **Queue** above the bottom action to slide the queue over your current link. Select it again to return. Active file transfers show progress, speed, parallel streams and estimated time left when available. Stop, restart, and removal confirmations replace the same button. **Keep** cancels the change. Finished jobs leave the queue automatically. A **Done** row above **Queue** opens the containing folder. Select **×** to dismiss it without touching the file. Only the latest completed path is kept until opened, dismissed or replaced by another completion.

## Direct files

Check a direct file link. Sable displays the name, available size, and destination. Select **Add download** to queue it. Expand **Verify a checksum** if you have a SHA-256 value from a trusted publisher.

Sable supports public HTTP and HTTPS links. HTTPS is preferred. Plain HTTP requires confirmation. The downloader verifies redirects and blocks local and private destinations. It uses one connection for small files and when safe byte ranges are unavailable. Resumable files of 32 MiB or more start with up to 16 parallel ranges. As each range finishes, the next can begin immediately. Sable reduces concurrency when the server throttles requests.

**Resume** tries to keep confirmed bytes from the existing partial file. If the server changes the file or can no longer verify the ranges, Sable offers **Restart from zero**. A replacement link is checked again against the saved representation. Sable uses a separate name if the destination already has a file with that name.

## Clips and audio

Check a public YouTube or Vimeo video link. Choose **Video**, **MP3**, or **Original audio** where available. Quality buttons show **Best** and the available resolutions for that source. **Trim** shows two handles and editable whole-second **From** and **To** times. Drag the middle to move a selected range. Click the track to move the closer handle. Arrow keys adjust by one second, or five with Shift. The final tick includes the last fraction of a second. Switch between **Fast cut** and **Exact cut** for trimmed video. Sable's video tools do all processing locally.

| Choice | What to expect |
| --- | --- |
| Fast cut | Requests the selected section and copies compatible streams where supported. The start can land near a keyframe, and the site may send extra data. |
| Exact cut | Uses local encoding when trimming requires precise boundaries. |
| MP3 | Preserves compatible MP3 audio when possible. Other audio formats are converted locally. |
| Original audio | Keeps an available audio stream and can repackage it without encoding. |

Some sites or individual videos may not support partial transfer. Sable can reuse completed, verified video input when processing is interrupted. A partial transfer with no verified checkpoint requires **Restart from zero**. Playlists, live streams and videos that require authentication or are DRM-protected are outside the supported flow.

[yt-dlp section selection](https://github.com/yt-dlp/yt-dlp#video-selection) · [FFmpeg seeking](https://ffmpeg.org/ffmpeg.html#Main-options) · [yt-dlp JavaScript runtime requirements](https://github.com/yt-dlp/yt-dlp/wiki/EJS)

## Locking, storage, and cleanup

- Sable transfers one job at a time. When Sable locks, the running transfer can continue, its details are hidden, and the queued jobs wait. Any separate local conversion stage waits for unlock. Exiting Sable or disabling Downloads stops its workers and keeps recoverable progress.
- The Windows Downloads folder is the default destination. Download settings accepts a different existing folder. Completed files and their partial data are ordinary files outside the vault. They are not included in vault backups. The queue and direct resume record use Windows device protection. A queue copied to another machine or account may be unreadable there.
- **Clear unused cache** shows the space available to reclaim after a job or its temporary files are retired. It skips active, queued, paused, and failed jobs until you remove the job from the queue. Removing a queue entry does not delete a completed file.
- **Verify video tools** checks the pinned copies and repairs them from their verified sources where needed. Tool updates are delivered in a compatible Sable build. Sable does not request browser cookies, install a browser extension, or monitor clipboard changes for downloads. Clipboard input requires a paste or an explicit click on a Choose first or Start now entry.

[yt-dlp license information](https://github.com/yt-dlp/yt-dlp#licensing) · [FFmpeg license information](https://ffmpeg.org/legal.html) · [Deno license](https://github.com/denoland/deno/blob/main/LICENSE.md)
