import type { SVGProps } from 'react';

interface BrandLogoProps extends SVGProps<SVGSVGElement> {
  size?: number;
}

/**
 * 1:1 pure SVG recreation of PathPilot Plan B icon:
 * Monochrome vertical fluid curve on the right with two C¹ tangent-continuous
 * filaments branching left into two luminous dots. Zero box, zero gradient.
 */
export function BrandLogo({ size = 24, className, ...props }: BrandLogoProps) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 32 32"
      fill="none"
      xmlns="http://www.w3.org/2000/svg"
      className={className}
      aria-hidden="true"
      {...props}
    >
      <path
        d="M24.2 3.5C21.8 7.8 21.1 12.1 21.4 16C21.7 19.9 22.8 24.2 21.0 28.5"
        stroke="currentColor"
        strokeWidth="2.1"
        strokeLinecap="round"
      />
      <path
        d="M21.4 16C17.2 16 14.3 12.5 9.2 10.6"
        stroke="currentColor"
        strokeWidth="1.65"
        strokeLinecap="round"
      />
      <path
        d="M21.4 16C17.2 16 14.3 19.5 9.2 21.4"
        stroke="currentColor"
        strokeWidth="1.65"
        strokeLinecap="round"
      />
      <circle cx="7.4" cy="10.2" r="2.15" fill="currentColor" />
      <circle cx="7.4" cy="21.8" r="2.15" fill="currentColor" />
    </svg>
  );
}
