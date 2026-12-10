import React from 'react';

// The original logo colour.
export const LOGO_COLOR = '#336699';

// The NanoBot robot logo. Drawn in currentColor, so it takes the colour of the text around it unless a
// colour is given (white on the blue app bar, the logo blue for the faint page background).
const NanoBotLogo: React.FC<{ height?: number | string; color?: string; style?: React.CSSProperties }> = ({
  height = 28,
  color,
  style,
}) => (
  <svg
    viewBox="0 0 320 397"
    height={height}
    aria-hidden
    focusable="false"
    fill="none"
    stroke="currentColor"
    strokeWidth={12}
    strokeLinecap="round"
    strokeLinejoin="round"
    style={{ color, ...style }}
  >
    {/* antenna */}
    <circle cx={160} cy={31} r={26} strokeWidth={11} />
    <line x1={162} y1={57} x2={162} y2={86} />
    {/* side whiskers */}
    <line x1={7} y1={51} x2={7} y2={66} strokeWidth={13} />
    <line x1={7} y1={88} x2={7} y2={180} strokeWidth={13} />
    <line x1={313} y1={51} x2={313} y2={66} strokeWidth={13} />
    <line x1={313} y1={88} x2={313} y2={180} strokeWidth={13} />
    {/* head */}
    <rect x={42} y={90} width={240} height={160} rx={56} strokeWidth={13} />
    {/* ears */}
    <rect x={21} y={148} width={22} height={58} rx={7} fill="currentColor" stroke="none" />
    <rect x={281} y={148} width={22} height={58} rx={7} fill="currentColor" stroke="none" />
    {/* eyes */}
    <circle cx={104} cy={168} r={32} fill="currentColor" stroke="none" />
    <circle cx={219} cy={168} r={32} fill="currentColor" stroke="none" />
    {/* neck and shoulders */}
    <rect x={116} y={255} width={92} height={13} rx={3} fill="currentColor" stroke="none" />
    <rect x={116} y={275} width={92} height={22} rx={8} fill="currentColor" stroke="none" />
    {/* body */}
    <path d="M104 299 H218 L262 391 H62 Z" />
  </svg>
);

export default NanoBotLogo;
