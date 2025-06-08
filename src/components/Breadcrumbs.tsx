import React from 'react';
import './Breadcrumbs.css';

interface BreadcrumbsProps {
  path: string;
  onNavigate: (newPath: string) => void;
}

const Breadcrumbs: React.FC<BreadcrumbsProps> = ({ path, onNavigate }) => {
  const segments = path.split(/[\\/]/).filter(Boolean);

  const handleClick = (index: number) => {
    // Reconstruct the path up to the clicked segment
    let newPath = segments.slice(0, index + 1).join('\\');
    // Handle Windows drive letters
    if (/^[A-Z]:$/.test(newPath)) {
      newPath += '\\';
    }
    onNavigate(newPath);
  };

  return (
    <nav className="breadcrumbs">
      <button onClick={() => onNavigate('/')} className="breadcrumb-segment">
        Home
      </button>
      {segments.map((segment, index) => (
        <React.Fragment key={index}>
          <span className="breadcrumb-separator">{'>'}</span>
          <button onClick={() => handleClick(index)} className="breadcrumb-segment">
            {segment}
          </button>
        </React.Fragment>
      ))}
    </nav>
  );
};

export default Breadcrumbs; 