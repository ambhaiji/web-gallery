import React from 'react';
import './MediaItem.css'; // Import the CSS file
import { isImage } from '../utils/file-icons';

interface MediaItemProps {
  file: {
    absPath: string;
    name: string;
  };
}

const MediaItem: React.FC<MediaItemProps> = ({ file }) => {
  if (isImage(file.name)) {
    return (
      <div className="media-item">
        <img src={`/api/thumbnail?path=${encodeURIComponent(file.absPath)}`} alt={file.name} loading="lazy" />
      </div>
    );
  }

  if (file.name.endsWith('.mp4') || file.name.endsWith('.webm') || file.name.endsWith('.mov')) {
    return (
      <div className="media-item">
        <video controls preload="metadata">
          <source src={`/api/media?path=${encodeURIComponent(file.absPath)}#t=0.1`} type="video/mp4" />
          Your browser does not support the video tag.
        </video>
      </div>
    );
  }

  return (
    <div className="media-item">
      <div className="file-placeholder">
        <span>{file.name}</span>
      </div>
    </div>
  );
};

export default MediaItem;