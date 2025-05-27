import React, { useState } from 'react';
import './MediaItem.css'; // Import the CSS file

interface MediaItemProps {
  filePath: string;
}

const MediaItem: React.FC<MediaItemProps> = ({ filePath }) => {
  const [error, setError] = useState<string | null>(null);
  const [loaded, setLoaded] = useState(false); // To manage loading state for shimmer or placeholder

  const fileName = filePath.split(/[\\/]/).pop() || 'media file';
  const fileExtension = filePath.split('.').pop()?.toLowerCase();

  const isImage = /\.(jpeg|jpg|gif|png)$/i.test(filePath);
  const isVideo = /\.(mp4|mov|avi|mkv)$/i.test(filePath);

  const handleError = () => {
    setError(`Failed to load: ${fileName}`);
    setLoaded(true); // Mark as loaded to remove placeholder/shimmer
  };

  const handleLoad = () => {
    setLoaded(true);
  };

  if (error) {
    return (
      <div className="media-item-error">
        <p>{error}</p>
      </div>
    );
  }

  if (isImage) {
    return (
      <div className="media-item">
        <img
          src={`file://${filePath}`}
          alt={fileName}
          onError={handleError}
          onLoad={handleLoad}
          style={{ display: loaded ? 'block' : 'none' }} // Hide until loaded
        />
        {!loaded && <div className="media-item-placeholder">Loading Image...</div>} 
      </div>
    );
  } else if (isVideo) {
    return (
      <div className="media-item">
        <video
          controls
          onError={handleError}
          onLoadedData={handleLoad} // Use onLoadedData for video
          style={{ display: loaded ? 'block' : 'none' }} // Hide until loaded
        >
          <source src={`file://${filePath}`} type={`video/${fileExtension}`} />
          Your browser does not support the video tag.
          <span className="media-item-video-fallback-text">{fileName}</span>
        </video>
        {!loaded && <div className="media-item-placeholder">Loading Video...</div>}
      </div>
    );
  } else {
    // Fallback for unsupported types (though backend should filter)
    return (
      <div className="media-item-unsupported">
        <p>Unsupported file: {fileName}</p>
      </div>
    );
  }
};

export default MediaItem;
