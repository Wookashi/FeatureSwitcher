import { useId } from 'react';

interface BrandMarkProps {
  /** Width and height in pixels. */
  size?: number;
}

/**
 * The Feature Switcher mark: a white flag on the brand tile. The same drawing as public/favicon.svg,
 * so the tab icon, the top bar and the sign-in page show one logo.
 */
export function BrandMark({ size = 28 }: BrandMarkProps) {
  // A gradient id is global to the page; useId keeps two marks on one page from sharing it.
  const gradientId = `fs-bg-${useId().replace(/:/g, '')}`;
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 64 64"
      role="img"
      aria-label="Feature Switcher"
      style={{ display: 'block', flexShrink: 0, filter: 'drop-shadow(0 2px 6px rgba(59, 91, 253, 0.35))' }}
    >
      <defs>
        <linearGradient id={gradientId} x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stopColor="#3b5bfd" />
          <stop offset="1" stopColor="#7c5cff" />
        </linearGradient>
      </defs>
      <rect width="64" height="64" rx="15" fill={`url(#${gradientId})`} />
      <rect x="17" y="11" width="6" height="43" rx="3" fill="#fff" />
      <path d="M22 13h24.5a1.5 1.5 0 0 1 1.2 2.4L42 23.5l5.7 8.1a1.5 1.5 0 0 1-1.2 2.4H22z" fill="#fff" />
    </svg>
  );
}
