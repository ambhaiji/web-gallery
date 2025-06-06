import React, { useState, useEffect } from 'react';
import './MediaItem.css'; // Import the CSS file

interface MediaItemProps {
  file: File;
}

const MediaItem: React.FC<MediaItemProps> = ({ file }) => {
  const [objectUrl, setObjectUrl] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (file) {
      const url = URL.createObjectURL(file);
      setObjectUrl(url);
      return () => URL.revokeObjectURL(url);
    }
  }, [file]);

  if (error) {
    return <div className="media-item error">{error}</div>;
  }

  if (!objectUrl) {
    return <div className="media-item loading">Loading...</div>;
  }

  if (file.type.startsWith('image/')) {
    return (
      <div className="media-item">
        <img src={objectUrl} alt={file.name} />
      </div>
    );
  }

  if (file.type.startsWith('video/')) {
    return (
      <div className="media-item">
        <video src={objectUrl} controls>
          Your browser does not support the video tag.
        </video>
      </div>
    );
  }

  return <div className="media-item error">Unsupported media type</div>;
};

export default MediaItem;