import { base, files, newest, pictures, released, repo } from "../../site.config.mjs";
import { GitHubIcon, systemIcons } from "../components/Icons";
import { CopyCommand, PageHeader } from "../components/Page";
import { here, isForThisComputer, isPortable, kindOf, systemOf, systems } from "../data/systems";
import { ThreeLooks } from "../demo/scenes";
import { linked, t, type Key } from "../i18n";

const hints = { Windows: "dl.windows", Mac: "dl.mac", Linux: "dl.linux" } as const;
/** The visitor's system comes first. */
const inOrder = [...systems].sort((a, b) => Number(b === here) - Number(a === here));
const nameOf = (file: string) => (systemOf(file) === "Windows" ? t(isPortable(file) ? "dl.portable" : "dl.installer", { windows: kindOf(file) }) : kindOf(file));

const Outside = ({ to, of }: { to: string; of: Key }) => {
  const [before, link, after] = linked(of);
  return <>{before}<a href={to} target="_blank" rel="noopener noreferrer">{link}</a>{after}</>;
};

export default function Downloads() {
  return (
    <div className="wrap">
      <PageHeader pattern="downloads" title={t("nav.downloads")}>{t(released ? "dl.intro" : "dl.introSoon")}</PageHeader>
      {pictures["all-three"] ? <img className="all-three" src={`${base}assets/site/${pictures["all-three"]}`} alt={t("dl.three")} width={2400} height={1240} fetchPriority="high" decoding="async" />
        : <div className="picture all-three"><div className="scene" role="img" aria-label={t("dl.three")}><ThreeLooks /></div></div>}

      {!released && (
        <section className="soon">
          <h2>{t("dl.soon.t")}</h2>
          <p>{t("dl.soon.1")}</p>
          <p>{t("dl.soon.2")}</p>
          <a href={repo} target="_blank" rel="noopener noreferrer" className="button primary"><GitHubIcon />{t("home.source")}</a>
        </section>
      )}

      <article className="release">
        {inOrder.map((system) => (
          <section key={system}>
            <h2>{systemIcons[system]}{system}</h2>
            <p className="quiet">{t(hints[system])}</p>
            <ul className="downloads">
              {files.filter((file) => systemOf(file) === system).map((file) => (
                <li key={file}>
                  <span>{nameOf(file)} {released && here !== "Mac" && isForThisComputer(file) && !isPortable(file) && <small>{t("dl.recommended")}</small>}</span>
                  {released ? <a href={newest + file} className="button">{t("home.download")}</a> : <small>{t("dl.soon")}</small>}
                </li>
              ))}
            </ul>
          </section>
        ))}
        {released && <p className="more"><a href={`${repo}/releases/latest`} target="_blank" rel="noopener noreferrer">{t("dl.changes")}</a></p>}
      </article>

      <div className="prose">
        <section>
          <h2>{t("dl.warn.t")}</h2>
          <p>{t("dl.warn.1")}</p>
          <p>{t("dl.warn.2")}</p>
          <ul>
            <li>{t("dl.warn.windows")}</li>
            <li><Outside of="dl.warn.mac" to="https://support.apple.com/en-us/102445" /></li>
            <li>{t("dl.warn.linux")}</li>
          </ul>
        </section>
        <section>
          <h2>{t("dl.check.t")}</h2>
          <p>{t("dl.check.1")}</p>
          <p>{t("dl.check.2")}</p>
          <p>{t("dl.check.3")}</p>
        </section>
      </div>

      <div className="commands">
        <CopyCommand label="Windows, PowerShell" command="Get-FileHash .\App-OddExplorer-Setup-x64.exe" />
        <CopyCommand label="Mac" command="shasum -a 256 App-OddExplorer-Mac-arm64.dmg" />
        <CopyCommand label="Linux" command="sha256sum App-OddExplorer-Linux-x64.AppImage" />
        <CopyCommand label={t("dl.build")} command={`git clone --recurse-submodules --shallow-submodules ${repo}.git`} />
      </div>
    </div>
  );
}
