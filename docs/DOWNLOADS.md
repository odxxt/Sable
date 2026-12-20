# Sable Downloads

In a Downloads-capable build, open **Settings → Plugins & modules → Sable Downloads**. Select **Install tools and enable** to verify and install the pinned Windows x64 video tools. Open **New entry → Extras → Sable Downloads** to use the queue in Sable's panel. The module is enabled per vault. The video tools are shared by Sable vaults under the same Windows account.

## Direct files

Paste a link explicitly, choose **File**, and select **Check link**. Sable displays the name, available size, and destination. Select **Add download** to queue it. Expand **Verify a checksum** if you have a SHA-256 value from a trusted publisher.

Sable supports public HTTP and HTTPS links. HTTPS is preferred. Plain HTTP requires confirmation. The downloader verifies redirects and blocks local and private destinations. It uses one connection for small files and when safe byte ranges are unavailable. Large, resumable files can use several connections and slow down when the server throttles them.

**Resume** tries to keep confirmed bytes from the existing partial file. If the server changes the file or can no longer verify the ranges, Sable offers **Restart from zero**. A replacement link is checked again against the saved representation. Sable uses a separate name if the destination already has a file with that name.

## Clips and audio

Choose **Video or audio**, check a supported public YouTube or Vimeo link, then pick from the available quality and output choices. **Trim** shows two handles and editable **From** and **To** times. Sable's video tools do all processing locally.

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
- **Verify video tools** checks the pinned copies and repairs them from their verified sources where needed. Tool updates are delivered in a compatible Sable build. Sable does not request browser cookies, install a browser extension, or read the clipboard until you explicitly paste.

[yt-dlp license information](https://github.com/yt-dlp/yt-dlp#licensing) · [FFmpeg license information](https://ffmpeg.org/legal.html) · [Deno license](https://github.com/denoland/deno/blob/main/LICENSE.md)
