# Security

Please report security problems privately via GitHub's **Report a vulnerability** button (Security tab) rather than in a public issue.

What the plugin can touch, by design:
- It **reads** movie files and Jellyfin's trickplay images.
- It **writes** only `<movie>-trailer.mp4` files next to movies, and only deletes files it made itself (they carry a `PreviewClips:` tag in their metadata).
- Its API endpoints require an administrator.
