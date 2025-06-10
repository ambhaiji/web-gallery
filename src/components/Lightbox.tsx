import React, { useEffect, useRef } from 'react';
import { Entry } from '../types';
import './Lightbox.css';
import { API_URL } from '../utils/constants';

interface LightboxProps {
  media: Entry;
  onClose: () => void;
  onPrev?: () => void;
  onNext?: () => void;
  onPlayMedia: (mediaElement: HTMLMediaElement | null) => void;
  currentlyPlayingMedia: HTMLMediaElement | null;
}

const Lightbox: React.FC<LightboxProps> = ({ media, onClose, onPrev, onNext, onPlayMedia, currentlyPlayingMedia }) => {
  const mediaRef = useRef<HTMLVideoElement | HTMLAudioElement>(null);

  useEffect(() => {
    if (currentlyPlayingMedia && mediaRef.current && currentlyPlayingMedia !== mediaRef.current) {
      currentlyPlayingMedia.pause();
    }
  }, [currentlyPlayingMedia]);

  useEffect(() => {
    const handleKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
      if (e.key === 'ArrowLeft' && onPrev) onPrev();
      if (e.key === 'ArrowRight' && onNext) onNext();
    };
    window.addEventListener('keydown', handleKey);
    return () => window.removeEventListener('keydown', handleKey);
  }, [onClose, onPrev, onNext]);

  const handlePlay = () => {
    if (mediaRef.current) {
      onPlayMedia(mediaRef.current);
    }
  };

  const isImage = /\.(jpe?g|png|gif|bmp|webp)$/i.test(media.name);
  const isVideo = /\.(mp4|webm|mov)$/i.test(media.name);
  const isAudio = /\.(mp3|wav)$/i.test(media.name);

  return (
    <div className="lightbox-overlay" onClick={onClose}>
      <div className="lightbox-content" onClick={e => e.stopPropagation()}>
        <button className="lightbox-close" onClick={onClose} aria-label="Close">×</button>
        {onPrev && <button className="lightbox-nav left" onClick={onPrev} aria-label="Previous">‹</button>}
        {onNext && <button className="lightbox-nav right" onClick={onNext} aria-label="Next">›</button>}
        <div className="lightbox-media">
          {isImage && <img src={`${API_URL}/api/file?path=${encodeURIComponent(media.absPath)}`} alt={media.name} />}
          {isVideo && <video ref={mediaRef as React.RefObject<HTMLVideoElement>} src={`${API_URL}/api/file?path=${encodeURIComponent(media.absPath)}`} controls autoPlay onPlay={handlePlay} />}
          {isAudio && <audio ref={mediaRef as React.RefObject<HTMLAudioElement>} src={`${API_URL}/api/file?path=${encodeURIComponent(media.absPath)}`} controls autoPlay onPlay={handlePlay} />}
          {!isImage && !isVideo && !isAudio && <div className="file-placeholder">{media.name}</div>}
        </div>
        <div className="lightbox-caption">{media.name}</div>
      </div>
    </div>
  );
};

export default Lightbox; 