import { useRef, useState } from "react";
import { Link } from "react-router";
import { discord, facts, issues, released, speed } from "../../site.config.mjs";
import Comparison from "../components/Comparison";
import FeatureBrowser from "../components/FeatureBrowser";
import FeaturePicture from "../components/FeaturePicture";
import { GetButtons } from "../components/Get";
import HeroDemo from "../components/HeroDemo";
import { systemIcons } from "../components/Icons";
import { Name } from "../components/Logo";
import { Linked } from "../components/Page";
import { BigLogo, FactPicture, OddOneOut, QuestionTiles, Strip } from "../components/Patterns";
import Numbers from "../components/Numbers";
import Race from "../components/Race";
import StickerPile from "../components/StickerPile";
import Terminal from "../components/Terminal";
import Title from "../components/Title";
import Yours from "../components/Yours";
import { featureText, highlights } from "../data/features";
import { systems } from "../data/systems";
import { t, type Key } from "../i18n";

const questions = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12] as const;

export default function Home() {
  const [question, setQuestion] = useState(0);
  const list = useRef<HTMLDivElement>(null);
  const choose = (n: number) => {
    list.current!.querySelectorAll("details").forEach((item, i) => { item.open = i === n - 1 && !item.open; });
    list.current!.children[n - 1].scrollIntoView({ block: "nearest", behavior: "smooth" });
  };

  return (
    <>
      <HeroDemo>
        <div className="hero-name"><Name /></div>
        <h1>{t("home.tagline")}</h1>
        <p>{t("home.desc")} {t(speed.length ? "home.wordsFast" : "home.words")}</p>
        <GetButtons />
        <ul className="systems">
          {systems.map((system) => <li key={system}><Link to="/downloads/">{systemIcons[system]}{system}</Link></li>)}
        </ul>
        {!released && <p className="works">{t("home.works")}</p>}
      </HeroDemo>

      <section className="wrap highlights">
        {highlights.map((feature) => (
          <article key={feature.id}>
            <FeaturePicture feature={feature} />
            <div>
              <h2>{featureText(feature, "t")}</h2>
              <p>{featureText(feature, "d")}</p>
            </div>
          </article>
        ))}
        <BigLogo at="start" />
        <BigLogo at="into-features" />
      </section>

      <div className="band">
        <section className="wrap section">
          <Title>{t("home.everything")}</Title>
          {!released && <p className="lead">{t("home.planned")}</p>}
          <FeatureBrowser />
        </section>
      </div>

      <Yours />

      <section className="wrap section">
        <BigLogo at="into-comparison" />
        <Title>{t("home.good")}</Title>
        <dl className="facts">
          {facts.map((name) => (
            <div key={name}>
              <FactPicture of={name} />
              <dt>{t(`fact.${name}.t` as Key)}</dt>
              <dd>{name === "fast" ? speed[0].fact : <Linked of={`fact.${name}.d` as Key} to={["https://www.gnu.org/licenses/gpl-3.0.html"]} />}</dd>
            </div>
          ))}
        </dl>
        {speed.length > 0 && <div className="races">{speed.map((race) => <Race key={race.what} speed={race} />)}</div>}
      </section>

      <section className="wrap section">
        <Title>{t("term.t")}</Title>
        <p className="lead">{t("term.d")} {!released && t("term.soon")}</p>
        <Terminal />
      </section>

      <Strip />

      <div className="band">
        <section className="wrap section">
          <BigLogo at="into-about" />
          <Title>{t("home.compare")}</Title>
          <Comparison of="home" label={t("home.compare")} />
          <p className="quiet">{t("home.compareNote")} {!released && t("home.compareSoon")}</p>
          <p className="more"><Link to="/compare/">{t("home.compareMore")}</Link></p>
        </section>
      </div>

      <section className="wrap section about">
        <div>
          <Title>{t("about.t")}</Title>
          <p>{t("about.1")}</p>
          <Numbers />
        </div>
        <OddOneOut />
      </section>

      <section className="wrap section split">
        <div>
          <Title>{t("home.questions")}</Title>
          <QuestionTiles open={question} choose={choose} />
        </div>
        <div ref={list} className="questions">
          {questions.map((n) => (
            <details key={n} onToggle={(e) => { const { open } = e.currentTarget; setQuestion((now) => (open ? n : now === n ? 0 : now)); }}>
              <summary>{t(`q.${n}.q`)}</summary>
              <p><Linked of={`q.${n}.a`} to={[discord, issues]} /></p>
            </details>
          ))}
        </div>
      </section>

      <section className="last on-color">
        <StickerPile />
        <div>
          <h2>{t("home.first")}</h2>
          <GetButtons last />
        </div>
      </section>
    </>
  );
}
