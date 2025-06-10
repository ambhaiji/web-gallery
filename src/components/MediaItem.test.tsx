import React from 'react';
import { render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import MediaItem from './MediaItem';

// Mock URL.createObjectURL and URL.revokeObjectURL for jsdom
global.URL.createObjectURL = jest.fn(() => 'blob:http://localhost/fake-url');
global.URL.revokeObjectURL = jest.fn();

describe('MediaItem Component', () => {
  const mockImageEntry = { name: 'test.jpg', absPath: '/fake/path/test.jpg', isDirectory: false };
  const mockVideoEntry = { name: 'test.mp4', absPath: '/fake/path/test.mp4', isDirectory: false };
  const mockOtherEntry = { name: 'test.txt', absPath: '/fake/path/test.txt', isDirectory: false };
  
  test('renders image correctly', () => {
    render(<MediaItem file={mockImageEntry} viewMode="grid" onPlayMedia={() => {}} currentlyPlayingMedia={null} />);
    const img = screen.getByRole('img');
    expect(img).toBeInTheDocument();
    expect(img).toHaveAttribute('alt', 'test.jpg');
    expect(img).toHaveAttribute('src', expect.stringContaining('/api/thumbnail'));
  });

  test('renders video correctly', () => {
    const { container } = render(<MediaItem file={mockVideoEntry} viewMode="grid" onPlayMedia={() => {}} currentlyPlayingMedia={null} />);
    const video = container.querySelector('video');
    expect(video).toBeInTheDocument();
    expect(video).toHaveAttribute('controls');
  });
  
  test('renders placeholder for other file types', () => {
    render(<MediaItem file={mockOtherEntry} viewMode="grid" onPlayMedia={() => {}} currentlyPlayingMedia={null} />);
    expect(screen.getByText('test.txt')).toBeInTheDocument();
  });
});
