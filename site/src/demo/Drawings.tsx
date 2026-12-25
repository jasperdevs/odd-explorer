import type { ReactNode } from "react";
import { appIcons, type AppIcon as Name } from "../components/appIcons";
import type { Kind, Picture as PictureName } from "./files";

export const AppIcon = ({ of, className }: { of: Name; className?: string }) => <svg className={`app-icon ${className ?? ""}`} viewBox="0 0 20 20" fill="currentColor" aria-hidden="true"><path fillRule="evenodd" d={appIcons[of]} /></svg>;

const sheet = <><path fill="#fff" stroke="#9aa0a6" strokeWidth=".8" d="M4 1.500h8l4 4v13H4z" /><path fill="#e3e6e9" stroke="#9aa0a6" strokeWidth=".8" d="M12 1.500v4h4z" /></>;
const lines = <path stroke="#8a939b" strokeWidth=".8" d="M6 8.500h8M6 10.500h8M6 12.500h8M6 14.500h5" />;
const folder = <><path fill="#e9a50f" d="M1 4.500C1 3.700 1.700 3 2.500 3h4.200l2 2h8.800c.8 0 1.500.7 1.500 1.500V9H1z" /><path fill="#ffd257" d="M1 7.500h18v8c0 .8-.7 1.500-1.500 1.500h-15c-.8 0-1.500-.7-1.500-1.500z" /></>;
/** What Windows shows for a file, in its colors. The other systems show the plain icons. */
const colored: Record<Kind, ReactNode> = {
  folder, document: <>{sheet}{lines}</>, picture: sheet,
  code: <>{sheet}<path fill="none" stroke="#1b44d2" strokeWidth="1.1" d="M8.500 9 6.300 11.200l2.200 2.200M11.500 9l2.200 2.200-2.200 2.200" /></>,
  archive: <>{folder}<path stroke="#8b6206" strokeWidth="1.400" strokeDasharray="1.400 1" d="M10 5v12" /></>,
  app: <><path fill="#fff" stroke="#9aa0a6" strokeWidth=".8" d="M1.500 3h17v14h-17z" /><path fill="#1b44d2" d="M5.500 5.500h9v9h-9z" /></>,
  video: <><rect x="1" y="4" width="18" height="12" rx="1.500" fill="#39424e" /><path fill="#fff" d="M8 7v6l5-3z" /></>,
  audio: <>{sheet}<path fill="none" stroke="#d1477a" strokeWidth="1.200" d="M8.500 14V8.500L13 7.500V13" /><circle cx="7.500" cy="14" r="1.400" fill="#d1477a" /><circle cx="12" cy="13" r="1.400" fill="#d1477a" /></>,
};
export const FileIcon = ({ of, look }: { of: Kind; look: string }) => look.startsWith("windows") ? <svg className="app-icon colored" viewBox="0 0 20 20" aria-hidden="true">{colored[of]}</svg> : <AppIcon of={of} />;

/** The made-up photos. */
const pictures: Record<PictureName, ReactNode> = {
  lake: (
    <>
      <path fill="#a9d3ee" d="M0 0h120v44H0z" /><circle cx="88" cy="17" r="7" fill="#fff6d6" />
      <path fill="#7fa3b8" d="M0 44 22 22l15 14 20-24 24 25 12-9 27 16z" /><path fill="#5f8a72" d="M0 45q30-10 60-4t60 0v6H0z" />
      <path fill="#2b7f98" d="M0 45h120v35H0z" /><path stroke="#8fcbd8" strokeWidth="1.2" d="M12 54h26M52 60h34M20 68h20M72 72h30M84 52h20" />
    </>
  ),
  sunset: (
    <>
      <path fill="#f59a63" d="M0 0h120v80H0z" /><path fill="#f9bd7c" d="M0 22h120v26H0z" /><circle cx="60" cy="47" r="13" fill="#fff0c2" />
      <path fill="#7b4a6d" d="M0 48h120v32H0z" /><path stroke="#f3a97a" strokeWidth="1.6" d="M46 54h28M50 60h20M42 67h36M54 74h14" /><path fill="#3c2a45" d="M14 58h30l-5 7H19zM28 57V36l13 19z" />
    </>
  ),
  meadow: (
    <>
      <path fill="#bfe0ee" d="M0 0h120v80H0z" /><path fill="#fff" d="M18 18a7 7 0 0 1 13-3 6 6 0 0 1 8 8H16a5 5 0 0 1 2-5zM80 26a6 6 0 0 1 11-2 5 5 0 0 1 7 6H78a4 4 0 0 1 2-4z" />
      <path fill="#7fb069" d="M0 50q34-16 70-6t50-4v40H0z" /><path fill="#5c8f4e" d="M0 62q40-10 120 0v18H0z" /><path fill="#3f6b3a" d="M88 48V34l-7 9 5-1-6 8zM88 34l8 9-5-1 6 8h-9z" />
      <g fill="#f5d547"><circle cx="20" cy="68" r="2" /><circle cx="36" cy="72" r="2" /><circle cx="58" cy="67" r="2" /><circle cx="78" cy="73" r="2" /></g>
    </>
  ),
  boat: (
    <>
      <path fill="#d7e6ea" d="M0 0h120v80H0z" /><path fill="#8fb3bf" d="M0 36h120v44H0z" /><path fill="#6f97a5" d="M0 36h120v5H0z" />
      <path fill="#c8483f" d="M34 50h52l-9 13H43z" /><path fill="#fff" d="M58 47V14L38 47zM62 47V20l18 27z" /><path stroke="#c5dbe2" strokeWidth="1.4" d="M10 58h16M92 62h20M28 71h30M74 73h26" />
    </>
  ),
  night: (
    <>
      <path fill="#1c2748" d="M0 0h120v80H0z" /><circle cx="92" cy="18" r="8" fill="#f4ecc8" /><g fill="#dfe6ff"><circle cx="18" cy="14" r="1" /><circle cx="40" cy="24" r="1" /><circle cx="62" cy="11" r="1" /><circle cx="74" cy="30" r="1" /><circle cx="28" cy="34" r="1" /></g>
      <path fill="#111a33" d="M0 52q30-12 60-4t60-2v34H0z" /><path fill="#e8a14a" d="M44 66 60 40l16 26z" /><path fill="#7a4a22" d="M57 66 60 52l3 14z" />
    </>
  ),
  receipt: (
    <>
      <path fill="#b98f66" d="M0 0h120v80H0z" /><path stroke="#a67d56" strokeWidth="1.4" d="M0 18h120M0 42h120M0 66h120" />
      <g transform="rotate(-5 60 40)"><path fill="#fff" d="M38 5h44v70l-5-4-6 4-6-4-5 4-6-4-6 4-5-4-5 4z" /><g fill="#2a2f35" fontWeight="600"><text x="43" y="15" fontSize="6">INVOICE</text><text x="43" y="54" fontSize="5">TOTAL 86.00</text></g><path stroke="#9aa3ab" strokeWidth="1.6" d="M43 23h33M43 29h26M43 35h30M43 41h20" /></g>
    </>
  ),
  sign: (
    <>
      <path fill="#cfe4ea" d="M0 0h120v80H0z" /><path fill="#8b9aa1" d="M56 60h8v20h-8z" /><rect x="18" y="8" width="84" height="54" rx="3" fill="#0b4f66" />
      <g fill="#fff" fontWeight="600"><text x="24" y="20" fontSize="7.5">Ferry timetable</text><text x="24" y="31" fontSize="6">Lake crossing</text><text x="24" y="42" fontSize="6.5">8:15 10:45 14:30</text><text x="24" y="54" fontSize="6">Harbour, pier 2</text></g>
    </>
  ),
};

export const Photo = ({ of }: { of: PictureName }) => <svg className="app-photo" viewBox="0 0 120 80" preserveAspectRatio="xMidYMid slice" aria-hidden="true">{pictures[of]}</svg>;
