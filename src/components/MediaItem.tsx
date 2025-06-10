import React, { useRef, useEffect } from 'react';
import './MediaItem.css'; // Import the CSS file
import { isImage } from '../utils/file-icons';
import { Entry } from '../types';
import { API_URL } from '../utils/constants';

interface MediaItemProps {
  file: {
    absPath: string;
    name: string;
    isDirectory?: boolean;
    size?: number;
    type?: string;
    modified?: string;
  };
  viewMode: 'grid' | 'list';
  searchTerm?: string;
  onPlayMedia: (mediaElement: HTMLMediaElement | null) => void;
  currentlyPlayingMedia: HTMLMediaElement | null;
}

interface HighlightProps {
  text: string;
  searchTerm?: string;
}

const Highlight: React.FC<HighlightProps> = ({ text, searchTerm }) => {
  if (!searchTerm) return <>{text}</>;
  
  const regex = new RegExp(`(${searchTerm})`, 'gi');
  const parts = text.split(regex);
  
  return (
    <>
      {parts.map((part, i) => 
        part.toLowerCase() === searchTerm.toLowerCase() 
          ? <mark key={i}>{part}</mark> 
          : <span key={i}>{part}</span>
      )}
    </>
  );
};

const MediaItem: React.FC<MediaItemProps> = ({ file, viewMode, searchTerm, onPlayMedia, currentlyPlayingMedia }) => {
  const formatDate = (dateString?: string) => dateString ? new Date(dateString).toLocaleDateString() : '';
  const videoRef = useRef<HTMLVideoElement>(null);
  const audioRef = useRef<HTMLAudioElement>(null);

  useEffect(() => {
    if (currentlyPlayingMedia && videoRef.current && currentlyPlayingMedia !== videoRef.current) {
      videoRef.current.pause();
    }
    if (currentlyPlayingMedia && audioRef.current && currentlyPlayingMedia !== audioRef.current) {
      audioRef.current.pause();
    }
  }, [currentlyPlayingMedia]);

  const handlePlay = (e: React.SyntheticEvent<HTMLMediaElement, Event>) => {
    onPlayMedia(e.currentTarget);
  };

  if (isImage(file.name)) {
    return (
      <div className={`media-item ${viewMode}`}>
        <img src={`/api/thumbnail?path=${encodeURIComponent(file.absPath)}`} alt={file.name} loading="lazy" />
        <div className="file-info">
          <span className="file-name">
            <Highlight text={file.name} searchTerm={searchTerm} />
          </span>
          {viewMode === 'list' && (
            <div className="metadata">
              {file.size && <span>{Math.round(file.size / 1024)} KB</span>}
              {file.type && <span>{file.type}</span>}
              {file.modified && <span>{formatDate(file.modified)}</span>}
            </div>
          )}
        </div>
      </div>
    );
  }

  if (file.name.endsWith('.mp4') || file.name.endsWith('.webm') || file.name.endsWith('.mov')) {
    return (
      <div className={`media-item ${viewMode}`}>
        <video ref={videoRef} controls preload="metadata" onPlay={handlePlay}>
          <source src={`${API_URL}/api/file?path=${encodeURIComponent(file.absPath)}#t=0.1`} type="video/mp4" />
          Your browser does not support the video tag.
        </video>
        <div className="file-info">
          <span className="file-name">
            <Highlight text={file.name} searchTerm={searchTerm} />
          </span>
          {viewMode === 'list' && (
            <div className="metadata">
              {file.size && <span>{Math.round(file.size / 1024)} KB</span>}
              {file.type && <span>{file.type}</span>}
              {file.modified && <span>{formatDate(file.modified)}</span>}
            </div>
          )}
        </div>
      </div>
    );
  }

  if (file.name.endsWith('.mp3') || file.name.endsWith('.wav')) {
    return (
      <div className={`media-item ${viewMode}`}>
        <audio ref={audioRef} controls onPlay={handlePlay}>
          <source src={`${API_URL}/api/file?path=${encodeURIComponent(file.absPath)}`} type="audio/mpeg" />
          Your browser does not support the audio tag.
        </audio>
        <div className="file-info">
          <span className="file-name">
            <Highlight text={file.name} searchTerm={searchTerm} />
          </span>
          {viewMode === 'list' && (
            <div className="metadata">
              {file.size && <span>{Math.round(file.size / 1024)} KB</span>}
              {file.type && <span>{file.type}</span>}
              {file.modified && <span>{formatDate(file.modified)}</span>}
            </div>
          )}
        </div>
      </div>
    );
  }

  return (
    <div className={`media-item ${viewMode}`}>
      <div className="file-placeholder">
        <span>
          <Highlight text={file.name} searchTerm={searchTerm} />
        </span>
      </div>
      <div className="file-info">
        <span className="file-name">
          <Highlight text={file.name} searchTerm={searchTerm} />
        </span>
        {viewMode === 'list' && (
          <div className="metadata">
            {file.size && <span>{Math.round(file.size / 1024)} KB</span>}
            {file.type && <span>{file.type}</span>}
            {file.modified && <span>{formatDate(file.modified)}</span>}
          </div>
        )}
      </div>
    </div>
  );
};

export default MediaItem;