# Web Gallery Application

This is a web-based media gallery application that allows you to browse, view, and play media files (images, videos, and audio) from your local file system. It features a responsive design, search functionality, and a lightbox for detailed media viewing.

## Features

*   **Media Browsing**: Navigate through directories and view supported media files.
*   **Supported Media Types**:
    *   Images: `.jpg`, `.jpeg`, `.png`, `.gif`, `.bmp`, `.webp`
    *   Videos: `.mp4`, `.webm`, `.mov`
    *   Audio: `.mp3`, `.wav`
*   **Search and Filter**: Easily find media files by searching their names, types, or modification dates.
*   **View Modes**: Toggle between a grid view and a list view for media items.
*   **Lightbox Viewer**: Click on any media file to open it in a full-screen lightbox for a detailed view.
*   **Single Media Playback**: When one video or audio file starts playing (either in the thumbnail preview or the lightbox), any other currently playing media will automatically pause.
*   **Theme Toggle**: Switch between dark and light themes for a personalized viewing experience.
*   **Windows Drive Support**: On Windows, you can browse through different drives.

## How to Use

### 1. Setup and Running the Application

To get started, navigate to the project root directory in your terminal and run the following command:

```bash
pnpm install
pnpm start
```

This command will:
*   Start the backend server (on port 3001) to serve your media files.
*   Start the frontend development server (on port 3000).
*   Automatically open the application in your default web browser.

### 2. Navigating the Gallery

*   **Browse Directories**: Click on a folder icon to enter a directory and view its contents.
*   **Go Up**: (If implemented, this would be a UI element or a specific path like `/` to go to drives on Windows). The application will automatically show you the contents of the current path.
*   **Windows Drives**: If you are on Windows, the root directory (`/`) will display a list of available drives (e.g., `C:`, `D:`). Click on a drive to enter it.

### 3. Viewing Media

*   **Thumbnail Previews**: Images, videos, and audio files will display small previews in the main gallery view. Videos and audio can be played directly from these previews.
*   **Lightbox**: Click on any media item (image, video, or audio) to open it in a full-screen lightbox.
    *   **Navigation in Lightbox**:
        *   Use the `‹` and `›` buttons to navigate to the previous or next media file in the current directory.
        *   Press the `Escape` key to close the lightbox.
*   **Single Playback**: Only one media file can play at a time. If you start playing a new video or audio, any other active media playback will automatically pause.

### 4. Searching and Filtering

*   **Search Bar**: Use the search input field in the header to filter media files. You can search by file name, type (e.g., "jpg", "mp4"), or modification date. The results will update in real-time.

### 5. Toggling View Mode

*   **Grid/List Buttons**: In the main gallery area, you'll find buttons (usually "Grid" and "List") to switch between the two display modes.

### 6. Changing Theme

*   **Theme Toggle Button**: Located in the sidebar, click the "🌙 Dark" or "☀️ Light" button to switch between the dark and light themes.

Enjoy your media browsing experience! 