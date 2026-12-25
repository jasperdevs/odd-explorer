import type { ReactNode } from "react";
import { Link } from "react-router";
import { discord, newest, released, repo } from "../../site.config.mjs";
import { DiscordIcon, DownloadIcon, GitHubIcon } from "./Icons";
import { mine } from "../data/systems";
import { t } from "../i18n";

/** A link to another site, in a new tab. */
export const Out = ({ to, className, children }: { to: string; className?: string; children: ReactNode }) => <a href={to} target="_blank" rel="noopener noreferrer" className={className}>{children}</a>;

export const JoinDiscord = () => <Out to={discord} className="button"><DiscordIcon />{t("discord.join")}</Out>;

/** The main button of a page. It knows the visitor's system, and does nothing until there is something to download. */
export function GetButton() {
  if (!released) return <button type="button" className="button primary" disabled>{t("home.soon")}</button>;
  return mine ? <a href={newest + mine} className="button primary"><DownloadIcon />{t("home.download")}</a>
    : <Link to="/downloads/" className="button primary"><DownloadIcon />{t("home.download")}</Link>;
}

/** The buttons of the first screen and of the last part. Only the last one has Discord too. */
export const GetButtons = ({ last }: { last?: boolean }) => (
  <div className="get">
    <GetButton />
    <Out to={repo} className="button"><GitHubIcon />GitHub</Out>
    {last && <JoinDiscord />}
  </div>
);
