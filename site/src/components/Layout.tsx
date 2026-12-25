import { useEffect, useRef, useState } from "react";
import { Link, NavLink, Outlet, useLocation } from "react-router";
import { base, oddSnap, released, repo } from "../../site.config.mjs";
import { GitHubIcon } from "./Icons";
import Logo, { Name } from "./Logo";
import { addressIn, language, languages, start, t, type Key } from "../i18n";

const titles: Record<string, Key> = { "/downloads": "nav.downloads", "/compare": "nav.compare", "/blog": "nav.blog", "/donate": "nav.donate", "/privacy": "foot.privacy" };

function Brand() {
  return (
    <Link to="/" className="brand" aria-label={t("nav.home")}>
      <Logo />
      <Name />
    </Link>
  );
}

export default function Layout() {
  const pathname = useLocation().pathname.replace(/(.)\/$/, "$1");
  const main = useRef<HTMLElement>(null);
  const [scrolled, setScrolled] = useState(window.scrollY > 8);

  useEffect(() => {
    const look = () => setScrolled(window.scrollY > 8);
    window.addEventListener("scroll", look, { passive: true });
    return () => window.removeEventListener("scroll", look);
  }, []);

  useEffect(() => {
    if (pathname.startsWith("/blog/")) return; // a post has its own
    const title = titles[pathname];
    document.title = pathname === "/" ? t("meta.title") : `${title ? t(title) : "404"} - OddExplorer`;
  }, [pathname]);

  return (
    <>
      <button type="button" className="skip" onClick={() => main.current?.focus()}>{t("nav.skip")}</button>

      {/* The home page starts with blue that goes all the way up. */}
      <header className={`nav ${pathname === "/" ? "over" : ""} ${scrolled ? "scrolled" : ""}`}>
        <div className="wrap">
          <Brand />
          <nav aria-label={t("nav.primary")}>
            <NavLink to="/downloads/">{t("nav.downloads")}</NavLink>
            <NavLink to="/compare/">{t("nav.compare")}</NavLink>
            <NavLink to="/donate/">{t("nav.donate")}</NavLink>
            <a href={repo} target="_blank" rel="noopener noreferrer" aria-label={t("nav.github")}><GitHubIcon /></a>
          </nav>
        </div>
      </header>

      <main ref={main} tabIndex={-1}>
        <Outlet />
      </main>

      <footer className="footer">
        <div className="wrap">
          <div>
            <Brand />
            <span>{t("foot.license")}</span>
          </div>
          <div>
            <a href={repo} target="_blank" rel="noopener noreferrer">GitHub</a>
            {/* The blog is only in English, at one address. */}
            {start === base ? <Link to="/blog/">{t("nav.blog")}</Link> : <a href={`${base}blog/`}>{t("nav.blog")}</a>}
            {released && <a href={`${repo}/releases`} target="_blank" rel="noopener noreferrer">{t("foot.changelog")}</a>}
            <Link to="/privacy/">{t("foot.privacy")}</Link>
            <a href={oddSnap} target="_blank" rel="noopener noreferrer">{t("foot.oddsnap")}</a>
            {languages.length > 1 && !/^\/blog(\/|$)/.test(pathname) && (
              <select aria-label={t("nav.language")} value={language} onChange={(e) => window.location.assign(addressIn(e.target.value))}>
                {languages.map((item) => <option key={item.code} value={item.code} lang={item.code}>{item.name}</option>)}
              </select>
            )}
          </div>
        </div>
      </footer>
    </>
  );
}
