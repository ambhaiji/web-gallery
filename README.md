# Local Media Browser

A modern, lightweight web application for browsing and viewing local media files (images and videos). Built with vanilla JavaScript, CSS, and HTML5.

![Local Media Browser Screenshot](https://via.placeholder.com/800x400?text=Local+Media+Browser+Preview)

## Features

- **📂 Local File Access**: Securely browse local directories using the File System Access API.
- **🖼️ Modern UI**: Clean, responsive grid layout with a masonry-style design.
- **🌙 Dark Mode**: Built-in dark mode support that persists user preference.
- **🔍 Search & Filter**: Real-time filtering of files by name.
- **⚡ Sorting**: Sort files by Name (A-Z, Z-A) or Size (Smallest, Largest).
- **📽️ Lightbox Viewer**: Full-screen media viewer for images and videos with keyboard navigation.
- **🖱️ Drag & Drop**: Drag a folder directly onto the page to open it.

## How to Run

Due to browser security restrictions (CORS), this application must be served via a local web server. It will not work if you simply open `index.html` directly.

### Prerequisites
- Python 3.x (recommended) OR Node.js

### Quick Start (Python)
1. Open a terminal in the project directory.
2. Run the following command:
   ```bash
   python -m http.server 8000
   ```
3. Open your browser and navigate to: [http://localhost:8000](http://localhost:8000)

### Quick Start (Node.js)
1. Install `http-server` globally (if not already installed):
   ```bash
   npm install -g http-server
   ```
2. Run the server:
   ```bash
   http-server .
   ```
3. Open the URL shown in the terminal.

## Browser Support
This application uses the **File System Access API**, which is currently supported in:
- Google Chrome
- Microsoft Edge
- Opera
- Brave

*Note: Firefox and Safari do not currently support the File System Access API.*

## License
MIT
