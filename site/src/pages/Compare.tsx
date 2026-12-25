import { discord, issues, released } from "../../site.config.mjs";
import Comparison from "../components/Comparison";
import { Linked, PageHeader } from "../components/Page";
import data from "../data/comparison.json";
import { t, type Key } from "../i18n";

export default function Compare() {
  return (
    <div className="wrap compare">
      <PageHeader pattern="compare" title={t("nav.compare")}>{t("cp.intro")}</PageHeader>
      {(["windows", "others"] as const).map((of) => (
        <section key={of}>
          <h2>{t(`cp.${of}`)}</h2>
          <Comparison of={of} label={t(`cp.${of}`)} />
        </section>
      ))}
      <p className="quiet">{t("home.compareNote").replace("* ", "")} {!released && t("home.compareSoon")}</p>
      <h2 className="which">{t("cp.which")}</h2>
      <div className="prose">
        {data.about.map(({ id, app, sources }) => (
          <section key={id} id={id}>
            <h2>{data.apps[app]}</h2>
            <p>{t(`cp.${id}.1` as Key)}</p>
            <p>{t(`cp.${id}.2` as Key)}</p>
            <p className="from">
              {t("cp.sources")}: {sources.map(([name, address], i) => <span key={address}>{i > 0 && ", "}<a href={address} target="_blank" rel="noopener noreferrer">{name}</a></span>)}
            </p>
          </section>
        ))}
      </div>
      <p><Linked of="cp.wrong" to={[issues, discord]} /></p>
    </div>
  );
}
