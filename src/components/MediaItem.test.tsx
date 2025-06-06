import React from 'react';
import { render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import MediaItem from './MediaItem';

// Mock URL.createObjectURL and URL.revokeObjectURL for jsdom
global.URL.createObjectURL = jest.fn(() => 'blob:http://localhost/fake-url');
global.URL.revokeObjectURL = jest.fn();

describe('MediaItem Component', () => {
  test('renders image correctly', () => {
    const imageFile = new File([''], 'test.jpg', { type: 'image/jpeg' });
    render(<MediaItem file={imageFile} />);
    const img = screen.getByRole('img');
    expect(img).toBeInTheDocument();
    expect(img).toHaveAttribute('alt', 'test.jpg');
  });

  test('renders video correctly', () => {
    const videoFile = new File([''], 'test.mp4', { type: 'video/mp4' });
    const { container } = render(<MediaItem file={videoFile} />);
    const video = container.querySelector('video');
    expect(video).toBeInTheDocument();
    expect(video).toHaveAttribute('controls');
  });

  test('shows error for unsupported media type', () => {
    const textFile = new File([''], 'test.txt', { type: 'text/plain' });
    render(<MediaItem file={textFile} />);
    expect(screen.getByText('Unsupported media type')).toBeInTheDocument();
  });
});
