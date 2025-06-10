import React from 'react';
import { render, screen } from '@testing-library/react';
import MediaViewer from './MediaViewer';
import { Entry } from '../types';

describe('MediaViewer', () => {
  const imageEntry: Entry = { name: 'photo.jpg', absPath: '/fake/path/photo.jpg', isDirectory: false, size: 1024, type: 'image/jpeg', modified: new Date().toISOString() };
  const videoEntry: Entry = { name: 'movie.mp4', absPath: '/fake/path/movie.mp4', isDirectory: false, size: 2048, type: 'video/mp4', modified: new Date().toISOString() };
  const otherEntry: Entry = { name: 'doc.txt', absPath: '/fake/path/doc.txt', isDirectory: false, size: 512, type: 'text/plain', modified: new Date().toISOString() };

  it('renders image', () => {
    render(<MediaViewer media={imageEntry} />);
    expect(screen.getByRole('img')).toBeInTheDocument();
    expect(screen.getByText('photo.jpg')).toBeInTheDocument();
  });

  it('renders video', () => {
    const { container } = render(<MediaViewer media={videoEntry} />);
    expect(container.querySelector('video')).toBeInTheDocument();
    expect(screen.getByText('movie.mp4')).toBeInTheDocument();
  });

  it('renders fallback for other types', () => {
    render(<MediaViewer media={otherEntry} />);
    expect(screen.getByText('doc.txt')).toBeInTheDocument();
  });
}); 