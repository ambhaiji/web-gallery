import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import '@testing-library/jest-dom';
import MediaItem from './MediaItem'; // Adjust path as necessary

describe('MediaItem Component', () => {
  // Helper to silence console.error for specific tests where errors are expected
  let consoleErrorSpy: jest.SpyInstance;

  beforeEach(() => {
    // Spy on console.error and mock its implementation to avoid cluttering test output
    consoleErrorSpy = jest.spyOn(console, 'error').mockImplementation(() => {});
  });

  afterEach(() => {
    // Restore original console.error implementation
    consoleErrorSpy.mockRestore();
  });

  test('renders an <img> tag for image file paths', () => {
    const imagePath = '/path/to/image.jpg';
    render(<MediaItem filePath={imagePath} />);
    
    const imgElement = screen.getByRole('img');
    expect(imgElement).toBeInTheDocument();
    expect(imgElement).toHaveAttribute('src', `file://${imagePath}`);
    expect(imgElement).toHaveAttribute('alt', 'image.jpg');
  });

  test('renders a <video> tag for video file paths', () => {
    const videoPath = '/path/to/video.mp4';
    render(<MediaItem filePath={videoPath} />);
    
    const videoElement = screen.getByRole('generic', { name: ''}); // Videos don't have an explicit role, often need to find by source or other attributes
    // A better way might be to find the <source> element or test for video controls.
    // For simplicity, let's assume the outer div is 'media-item' and video is inside.
    const videoContainer = videoElement.querySelector('video');
    expect(videoContainer).toBeInTheDocument();
    expect(videoContainer).toHaveAttribute('controls');
    
    const sourceElement = videoContainer?.querySelector('source');
    expect(sourceElement).toBeInTheDocument();
    expect(sourceElement).toHaveAttribute('src', `file://${videoPath}`);
    expect(sourceElement).toHaveAttribute('type', 'video/mp4');
  });

  test('displays filename as alt text for images', () => {
    const imagePath = '/another/path/photo.png';
    render(<MediaItem filePath={imagePath} />);
    expect(screen.getByAltText('photo.png')).toBeInTheDocument();
  });

  test('displays filename in fallback text for videos', () => {
    const videoPath = '/videos/clip.mkv';
    render(<MediaItem filePath={videoPath} />);
    // The fallback text "fileName" is inside "media-item-video-fallback-text" span
    expect(screen.getByText('clip.mkv')).toBeInTheDocument();
  });
  
  test('shows an error message if image fails to load', () => {
    const imagePath = '/path/to/broken-image.gif';
    render(<MediaItem filePath={imagePath} />);
    
    const imgElement = screen.getByRole('img');
    // Simulate the onError event
    fireEvent.error(imgElement);
    
    // Check for error message (adjust text based on your MediaItem's error handling)
    expect(screen.getByText('Failed to load: broken-image.gif')).toBeInTheDocument();
    // Ensure the image itself is no longer displayed or is hidden
    // This depends on how your component handles the error state for display
  });

  test('shows an error message if video fails to load', () => {
    const videoPath = '/path/to/broken-video.webm';
    render(<MediaItem filePath={videoPath} />);
    
    const videoElement = screen.getByRole('generic', { name: ''}).querySelector('video');
    expect(videoElement).toBeInTheDocument(); // Ensure video element is there first
    
    // Simulate the onError event on the video element
    fireEvent.error(videoElement as HTMLVideoElement);
    
    // Check for error message
    expect(screen.getByText('Failed to load: broken-video.webm')).toBeInTheDocument();
  });

  test('renders placeholder initially for images and hides it after load', () => {
    const imagePath = '/path/image.jpeg';
    render(<MediaItem filePath={imagePath} />);
    
    // Placeholder should be visible
    expect(screen.getByText('Loading Image...')).toBeInTheDocument();
    const imgElement = screen.getByRole('img');
    expect(imgElement).toHaveStyle('display: none'); // Initially hidden

    // Simulate onLoad event
    fireEvent.load(imgElement);
    
    // Placeholder should be gone, image should be visible
    expect(screen.queryByText('Loading Image...')).not.toBeInTheDocument();
    expect(imgElement).toHaveStyle('display: block');
  });

  test('renders placeholder initially for videos and hides it after load', () => {
    const videoPath = '/path/video.avi';
    render(<MediaItem filePath={videoPath} />);
    
    expect(screen.getByText('Loading Video...')).toBeInTheDocument();
    const videoElement = screen.getByRole('generic', {name: ''}).querySelector('video');
    expect(videoElement).toBeInTheDocument();
    expect(videoElement).toHaveStyle('display: none');

    fireEvent(videoElement as HTMLVideoElement, new Event('loadeddata')); // Simulate onLoadedData
    
    expect(screen.queryByText('Loading Video...')).not.toBeInTheDocument();
    expect(videoElement).toHaveStyle('display: block');
  });
  
  test('renders unsupported file message for unknown extensions', () => {
    const unsupportedPath = '/path/document.txt';
    render(<MediaItem filePath={unsupportedPath} />);
    expect(screen.getByText('Unsupported file: document.txt')).toBeInTheDocument();
  });

});
