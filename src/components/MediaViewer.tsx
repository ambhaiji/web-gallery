import React from 'react';
import { Entry } from '../types';
import './MediaViewer.css';

interface MediaViewerProps {
  media: Entry;
}

const MediaViewer: React.FC<MediaViewerProps> = ({ media }) => {
  const isImage = /\.(jpe?g|png|gif|bmp|webp)$/i.test(media.name);
  const isVideo = /\.(mp4|webm|mov)$/i.test(media.name);

  return (
    <div className="media-viewer">
      <h3>{media.name}</h3>
      {isImage && (
        <img src={`/api/media?path=${encodeURIComponent(media.absPath)}`} alt={media.name} />
      )}
      {isVideo && (
        <video src={`/api/media?path=${encodeURIComponent(media.absPath)}`} controls />
      )}
      {/* Add more detailed metadata here later */}
    </div>
  );
};

export default MediaViewer; 