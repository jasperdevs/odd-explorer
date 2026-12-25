import FeaturePicture from "./FeaturePicture";
import Title from "./Title";
import { featureText, features } from "../data/features";
import { language, t, type Key } from "../i18n";

// Counted in the app: list, details, grid and columns, the kinds in its filter, the systems, and no account at all.
const amounts: [number, Key][] = [[4, "yours.views"], [8, "yours.kinds"], [3, "yours.systems"], [0, "yours.accounts"]];

/** What you can change about it. */
export default function Yours() {
  return (
    <section className="wrap section yours">
      <Title>{t("g.yours")}</Title>
      <p className="lead">{t("yours.d")}</p>
      <dl className="amounts">
        {amounts.map(([amount, name]) => <div key={name}><dt>{t(name)}</dt><dd>{amount.toLocaleString(language)}</dd></div>)}
      </dl>
      <div className="cards">
        {["looks", "views", "sidebar", "settings"].map((id) => (
          <article key={id}>
            <FeaturePicture feature={features[id]} />
            <div>
              <h3>{featureText(features[id], "t")}</h3>
              <p>{featureText(features[id], "d")}</p>
            </div>
          </article>
        ))}
      </div>
    </section>
  );
}
