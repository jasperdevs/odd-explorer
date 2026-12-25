import { LOGO, LOGO_BOX, NAME, NAME_BOX, NAME_LOGO } from "./Logo.data";

export { LOGO };

/** The name in the letters drawn for it. The logo is its O. */
export const Name = () => (
  <svg className="name" viewBox={NAME_BOX} fill="currentColor" role="img" aria-label="OddExplorer">
    <g transform={NAME_LOGO}><path className="burst" fillRule="evenodd" d={LOGO} /></g>
    <path fillRule="evenodd" d={NAME} />
  </svg>
);

/** The folder, in the color of the text around it. */
export default function Logo() {
  return (
    <svg className="logo" viewBox={LOGO_BOX} fill="currentColor" aria-hidden="true">
      <path fillRule="evenodd" d={LOGO} />
    </svg>
  );
}
