import { LOGO, LOGO_BOX, NAME, NAME_BOX, NAME_LETTERS, NAME_LOGO } from "./Logo.data";

export { LOGO };

/** The name in Oddface. The logo is its O, a folder in a burst, and now and then it lets three sheets out. */
export const Name = () => (
  <svg className="name" viewBox={NAME_BOX} fill="currentColor" role="img" aria-label="OddExplorer">
    <g transform={NAME_LOGO}>
      {[-1, 0, 1].map((side) => <g key={side} transform={`translate(${512 + side * 190} 250)`}><rect className={`sheet ${side < 0 ? "left" : side ? "right" : ""}`} x="-60" y="-75" width="120" height="150" rx="22" /></g>)}
      <path className="burst" fillRule="evenodd" d={LOGO} />
    </g>
    <path transform={NAME_LETTERS} fillRule="evenodd" d={NAME} />
  </svg>
);

/** The logo, in the color of the text around it. */
export default function Logo() {
  return (
    <svg className="logo" viewBox={LOGO_BOX} fill="currentColor" aria-hidden="true">
      <path fillRule="evenodd" d={LOGO} />
    </svg>
  );
}
