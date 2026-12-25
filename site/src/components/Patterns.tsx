import { useEffect, useRef, useState, type CSSProperties, type ReactNode } from "react";
import { LOGO } from "./Logo";
import { LOGO_SQUARE } from "./Logo.data";
import { t } from "../i18n";

/** Pictures made from the logo. Each one shows what its place on the page is about, and moves while it can be seen. */
function Moving({ name, children }: { name: string; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  const [seen, setSeen] = useState(false);
  useEffect(() => {
    const watcher = new IntersectionObserver(([entry]) => setSeen(entry.isIntersecting));
    watcher.observe(ref.current!);
    return () => watcher.disconnect();
  }, []);
  return <div ref={ref} className={`moving ${name} ${seen ? "" : "unseen"}`} aria-hidden="true">{children}</div>;
}

const SOLID = "var(--brand-solid)", DARK = "var(--brand-dark)", LIGHT = "var(--brand-light)", PALE = "var(--brand-pale)", SOFT = "var(--brand-soft)", FAINT = "var(--brand-faint)", WHITE = "#fff", RED = "var(--brand-detail)", BLACK = "var(--brand-ink)";
/** Like everybody's folder, 46 by 38, around 0, 0. */
const FOLDER = "M-23-12a7 7 0 0 1 7-7h9l6 6h17a7 7 0 0 1 7 7v18a7 7 0 0 1-7 7h-32a7 7 0 0 1-7-7z";
const range = (n: number) => Array.from({ length: n }, (_, i) => i);
const stroke = (color: string, width = 5) => ({ fill: "none", stroke: color, strokeWidth: width, strokeLinecap: "round", strokeLinejoin: "round" }) as const;
const wait = (seconds: number) => ({ animationDelay: `${seconds}s` }) as CSSProperties;

/** The logo around a point, this wide. What moves goes in the group, so it turns around that point. */
function Mark({ x, y, size, fill = WHITE, className, style }: { x: number; y: number; size: number; fill?: string; className?: string; style?: CSSProperties }) {
  return (
    <g transform={`translate(${x} ${y})`}>
      <g className={className} style={style}>
        <g transform={`scale(${size / 810}) translate(-512 -526)`}>
          <path d={LOGO} fill={fill} fillRule="evenodd" />
        </g>
      </g>
    </g>
  );
}

const Panel = ({ children }: { children: ReactNode }) => (
  <svg viewBox="0 0 420 185" preserveAspectRatio="xMidYMid slice"><path fill={SOLID} d="M0 0h420v185H0z" />{children}</svg>
);

const Large = () => <i><svg viewBox={LOGO_SQUARE}><path d={LOGO} fill="currentColor" fillRule="evenodd" /></svg></i>;

/** A large, faint logo that runs from one part of the home page into the next, behind everything. Now and then it turns. */
export const BigLogo = ({ at }: { at: "start" | "into-features" | "into-comparison" | "into-about" }) => <Moving name={`big-logo ${at}`}><Large /></Moving>;

/** The same on the other pages, cut off by an edge. */
export const Backdrop = ({ of }: { of: "low" | "left" | "peek" | "roll" }) => <Moving name={`backdrop ${of}`}><Large /></Moving>;

/** At the top: two large logos behind the text. */
export const HeroBursts = () => <div className="bursts" aria-hidden="true"><i /><i /></div>;

/**
 * This site's own movement: a folder that opens and lets things out. It is 80 wide around 0, 0, and what is in it stands
 * behind its front. Without motion it is open, and everything is out.
 */
function Open({ x = 0, y = 0, size = 1, back = PALE, front = SOFT, className = "", children }: { x?: number; y?: number; size?: number; back?: string; front?: string; className?: string; children?: ReactNode }) {
  return (
    <g transform={`translate(${x} ${y}) scale(${size})`} className={`folder ${className}`}>
      <path fill={back} d="M-40-24a6 6 0 0 1 6-6h20l9 9h39a6 6 0 0 1 6 6v45a6 6 0 0 1-6 6h-68a6 6 0 0 1-6-6z" />
      {children}
      <path className="flap" fill={front} d="M-40-10h80v40a6 6 0 0 1-6 6h-68a6 6 0 0 1-6-6z" />
    </g>
  );
}

/** At the bottom: a folder at the edge. Its back is behind the stickers that come out of it, its front before them. */
export const FolderBack = () => <svg className="big-folder" viewBox="-58 -34 116 70" aria-hidden="true"><path fill={DARK} d="M-40-24a6 6 0 0 1 6-6h20l9 9h39a6 6 0 0 1 6 6v51h-80z" /></svg>;
export const FolderFront = () => <svg viewBox="-58 -34 116 70" aria-hidden="true"><path className="big-flap" fill={PALE} d="M-40-4a6 6 0 0 1 6-6h68a6 6 0 0 1 6 6v40h-80z" /></svg>;

/**
 * A row of folders that goes on one at a time. The one in the middle opens, and its logo comes out. Only transforms and
 * opacity move, so that all of it starts over in the same frame, which cannot be seen.
 */
export function Strip() {
  const middle = 17, box = "-46 -58 92 100";
  return (
    <Moving name="strip">
      <div className="line">
        {range(middle * 2 + 2).map((i) => (
          <span key={i}>
            <svg viewBox={box}><Open className="shut" /></svg>
            {i <= middle + 1 && <span className={i <= middle ? "out" : "out next"}><svg viewBox={box}><Open><Mark x={0} y={-24} size={58} className="comes-out" /></Open></svg></span>}
          </span>
        ))}
      </div>
    </Moving>
  );
}

/** About the name: rows of the same folder, until one turns into the logo and the others make room. */
export function OddOneOut() {
  const odd = { x: 4, y: 1 };
  return (
    <Moving name="odd-one">
      <svg viewBox="0 0 616 352">
        <path fill={SOLID} d="M0 0h616v352H0z" />
        {range(7).flatMap((i) => range(4).map((j) => {
          const dx = i - odd.x, dy = j - odd.y, far = Math.hypot(dx, dy), push = 21 / far ** 1.4;
          const style = { "--x": `${(dx / far) * push}px`, "--y": `${(dy / far) * push}px`, "--turn": `${(dx * 9) / far ** 1.4}deg` } as CSSProperties;
          return far > 0 && <g key={`${i} ${j}`} transform={`translate(${i * 84 + 56} ${j * 84 + 50})`}><path className="pushed" style={style} d={FOLDER} fill="none" stroke={PALE} strokeWidth="9" /></g>;
        }))}
        <g transform={`translate(${odd.x * 84 + 56} ${odd.y * 84 + 50})`}><path className="was-plain" d={FOLDER} fill="none" stroke={PALE} strokeWidth="9" /></g>
        <Mark x={odd.x * 84 + 56} y={odd.y * 84 + 50} size={104} className="is-odd" />
      </svg>
    </Moving>
  );
}

const HEART = "M0 13C-9 6-13 1-13-5a7 7 0 0 1 13-3.500A7 7 0 0 1 13-5C13 1 9 6 0 13z";

/** The same folder many times, faint, and the one that this page is about in the middle. */
const Among = ({ children }: { children: ReactNode }) => (
  <Panel>
    {range(7).flatMap((i) => range(3).map((j) => (i < 2 || i > 4) && <g key={`${i} ${j}`} transform={`translate(${i * 62 + 24} ${j * 60 + 33}) scale(0.72)`}><path d={FOLDER} fill="none" stroke={LIGHT} strokeWidth="9" /></g>))}
    {children}
  </Panel>
);

/** Downloads: logos fall into a folder. */
const FallsIn = () => <Among><Open x={210} y={112} size={1.55}>{range(3).map((i) => <Mark key={i} x={(i - 1) * 23} y={i === 1 ? -30 : -20} size={27} className="falls-in" style={wait(i * 0.22)} />)}</Open></Among>;

/** Donate: hearts come out of it. */
const Hearts = () => <Among><Open x={210} y={118} size={1.5}>{range(3).map((i) => <g key={i} transform={`translate(${(i - 1) * 25} ${i === 1 ? -40 : -24})`}><path className="comes-out" style={wait(i * 0.12)} d={HEART} fill={WHITE} /></g>)}</Open></Among>;

/** Privacy: logos go in, and it stays shut. */
const Shut = () => (
  <Among>
    <Open x={210} y={104} size={1.7} className="shut">{range(3).map((i) => <Mark key={i} x={(i - 1) * 23} y={12} size={25} className="goes-in" style={wait(i * 0.22)} />)}</Open>
    <g transform="translate(210 126)"><path d="M-9-6v-6a9 9 0 0 1 18 0v6" {...stroke(DARK, 5)} /><rect x="-15" y="-7" width="30" height="24" rx="5" fill={DARK} /></g>
  </Among>
);

/** A page that is not there: the folder opens, and nothing is in it. */
const Empty = () => <Among><Open x={210} y={118} size={1.55}><g transform="translate(0 -30)"><path className="comes-out" d="M-14-16h19l9 9v23h-28z" fill="none" stroke={WHITE} strokeWidth="2.500" strokeDasharray="5 4" strokeLinejoin="round" /></g></Open></Among>;

/** Compare: the same folder for everyone, and one of them has the logo in it. */
const Comparing = () => (
  <Panel>
    {range(5).map((i) => <Open key={i} x={i * 84 + 42} y={112} size={i === 2 ? 1.05 : 0.8} back={i === 2 ? PALE : LIGHT} front={i === 2 ? SOFT : PALE} className={i === 2 ? "" : "shut"}>{i === 2 && <Mark x={0} y={-32} size={62} className="comes-out" />}</Open>)}
  </Panel>
);

const headers = { downloads: FallsIn, compare: Comparing, donate: Hearts, privacy: Shut, missing: Empty };
export type HeaderPattern = keyof typeof headers;
export function HeaderPicture({ of }: { of: HeaderPattern }) {
  const Picture = headers[of];
  return <Moving name="header-picture"><Picture /></Moving>;
}

const words = { fontWeight: 700, textAnchor: "middle", dominantBaseline: "central" } as const;

/** A folder like everybody has, around a point. */
const Plain = ({ x, y, className, style, color = PALE }: { x: number; y: number; className?: string; style?: CSSProperties; color?: string }) => (
  <g transform={`translate(${x} ${y})`}><path className={className} style={style} d={FOLDER} fill="none" stroke={color} strokeWidth="9" strokeLinejoin="round" /></g>
);

/** What each question is about, in the same order: [background, picture]. */
const tiles: [string, ReactNode][] = [
  [SOLID, <>{[[50, 30], [28, 68], [72, 68]].map(([x, y], i) => <g key={i} className="hop" style={wait(i * 0.4)}><Mark x={x} y={y} size={40} fill={i ? WHITE : FAINT} /></g>)}</>],
  [FAINT, <><Mark x={50} y={70} size={40} fill={SOLID} />{[14, 25, 36].map((r, i) => <path key={r} className="vanish" style={wait(-i * 0.15)} d={`M${50 - r} ${52 - r * 0.45}A${r * 1.25} ${r * 1.25} 0 0 1 ${50 + r} ${52 - r * 0.45}`} {...stroke(SOLID)} />)}<path className="slash" pathLength={1} d="M22 14 78 86" {...stroke(BLACK, 6)} /></>],
  [DARK, <><Plain x={34} y={34} /><Mark x={64} y={66} size={58} className="appear" /></>],
  [WHITE, <><g className="around"><path d="M50 12a38 38 0 0 1 38 38M50 88a38 38 0 0 1-38-38" {...stroke(SOLID, 6)} /><path d="m78 42 10 10 9-11M22 58 12 48 3 59" {...stroke(SOLID, 6)} /></g><Mark x={50} y={50} size={40} fill={SOLID} /></>],
  [LIGHT, <><path d="M16 34v46h68V34H50l-7-9H16z" fill={DARK} /><Mark x={50} y={44} size={42} className="drop-in" /><path d="M14 52h72l-5 32H19z" fill={FAINT} /></>],
  [BLACK, <><path d="m16 34 16 16-16 16" {...stroke(SOFT, 7)} /><path className="blink" d="M42 68h18" {...stroke(WHITE, 7)} /><Mark x={72} y={42} size={34} className="appear" /></>],
  [FAINT, <>{[14, 42, 70].map((y, i) => <g key={y}><rect x="12" y={y} width="52" height="16" rx="5" fill={SOLID} />{i === 1 ? <path className="blink" d="m75 45 11 11m0-11-11 11" {...stroke(RED, 6)} /> : <path d={`m74 ${y + 9} 5 5 9-11`} {...stroke(SOLID, 6)} />}</g>)}</>],
  [FAINT, <><Mark x={50} y={50} size={76} fill={SOLID} /><rect className="cover" x="8" y="36" width="84" height="28" fill={BLACK} /></>],
  [DARK, <><text className="swap" x="50" y="50" fontSize="50" fill={WHITE} {...words}>ei</text><text className="swap" style={wait(-2.5)} x="50" y="50" fontSize="50" fill={FAINT} {...words}>ie</text></>],
  [SOLID, <><path d="M28 78a17 17 0 0 1-2-34 24 24 0 0 1 46-3 19 19 0 0 1 2 37z" {...stroke(FAINT)} /><Mark x={50} y={58} size={34} className="go-up" /></>],
  [DARK, <>{range(9).map((i) => i !== 4 && <rect key={i} x={12 + (i % 3) * 29} y={12 + Math.floor(i / 3) * 29} width="18" height="18" rx="3" fill={PALE} />)}<Mark x={50} y={50} size={34} className="stand-out" /></>],
  [SOLID, <><path d="M20 16h60a9 9 0 0 1 9 9v34a9 9 0 0 1-9 9H48L31 84V68H20a9 9 0 0 1-9-9V25a9 9 0 0 1 9-9z" fill={WHITE} /><Mark x={50} y={42} size={40} fill={SOLID} className="stay-in" /></>],
];

/** What each fact is about, by its name in site.config.mjs. */
const factPictures: Record<string, [string, ReactNode]> = {
  fast: [SOLID, <>{[34, 50, 66].map((y, i) => <path key={y} className="vanish" style={wait(-i * 0.2)} d={`M${[16, 8, 20][i]} ${y}h22`} {...stroke(SOFT, 6)} />)}<Mark x={64} y={50} size={54} className="stay-in" /></>],
  free: [SOLID, <g className="heartbeat"><path d="M50 87C22 68 10 53 10 36a21 21 0 0 1 40-9 21 21 0 0 1 40 9c0 17-12 32-40 51z" fill={WHITE} /><Mark x={50} y={47} size={44} fill={SOLID} /></g>],
  open: [DARK, <><path d="M30 28 10 50l20 22M70 28l20 22-20 22" {...stroke(SOFT, 7)} /><Mark x={50} y={50} size={36} className="appear" /></>],
  modern: [FAINT, <><path d="M50 18H20a8 8 0 0 0-8 8v48a8 8 0 0 0 8 8h30z" fill={WHITE} /><path d="M50 18h30a8 8 0 0 1 8 8v48a8 8 0 0 1-8 8H50z" fill={BLACK} /><Mark x={50} y={50} size={46} fill={PALE} className="half-turn" /></>],
  local: [DARK, <><rect x="10" y="17" width="80" height="54" rx="7" fill={WHITE} /><path d="M50 72v12m-17 0h34" {...stroke(WHITE, 6)} /><Mark x={50} y={44} size={42} fill={SOLID} className="stay-in" /></>],
  account: [FAINT, <><circle cx="50" cy="36" r="17" fill={SOLID} /><path d="M18 86a32 27 0 0 1 64 0z" fill={SOLID} /><path className="slash" pathLength={1} d="M18 16 82 88" {...stroke(BLACK, 7)} /></>],
  portable: [SOLID, <g className="plug-in"><path d="M36 10h28v22H36z" fill={FAINT} /><path d="M43 17h5v7h-5zM52 17h5v7h-5z" fill={LIGHT} /><rect x="26" y="32" width="48" height="58" rx="9" fill={WHITE} /><Mark x={50} y={61} size={38} fill={SOLID} /></g>],
};

export const FactPicture = ({ of }: { of: string }) => {
  const [color, picture] = factPictures[of];
  return <Moving name="fact-picture"><svg viewBox="0 0 100 100" style={{ background: color }}><path fill={color} d="M0 0h100v100H0z" />{picture}</svg></Moving>;
};

/** Next to the questions: a tile for each, which opens it. The questions themselves do the same for a keyboard. */
export function QuestionTiles({ open, choose }: { open: number; choose: (question: number) => void }) {
  return (
    <Moving name="tiles">
      {tiles.map(([color, picture], i) => (
        <button key={i} type="button" tabIndex={-1} title={t(`q.${i + 1}.q` as Parameters<typeof t>[0])} className={open === i + 1 ? "current" : undefined} style={{ background: color }} onClick={() => choose(i + 1)}>
          <svg viewBox="0 0 100 100">{picture}</svg>
        </button>
      ))}
    </Moving>
  );
}
