import { repo } from "../../site.config.mjs";
import { PageHeader } from "../components/Page";
import { language, linked, t, type Key } from "../i18n";

const updatedAt = new Date(2026, 11, 24);

// Each section's paragraphs.
const sections: [Key, Key[]][] = [
  ["pv.collect.t", ["pv.collect.1", "pv.collect.2"]],
  ["pv.list.t", ["pv.list.1", "pv.list.2"]],
  ["pv.inside.t", ["pv.inside.1", "pv.inside.2", "pv.inside.3"]],
  ["pv.opened.t", ["pv.opened.1"]],
  ["pv.network.t", ["pv.network.1"]],
  ["pv.updates.t", ["pv.updates.1"]],
  ["pv.log.t", ["pv.log.1"]],
  ["pv.children.t", ["pv.children.1"]],
  ["pv.changes.t", ["pv.changes.1"]],
];

export default function Privacy() {
  const [beforeLink, link, afterLink] = linked("pv.contact.1");

  return (
    <div className="wrap prose">
      <PageHeader pattern="privacy" title={t("foot.privacy")}>{t("pv.intro")}</PageHeader>

      <p className="quiet">
        {t("pv.updated", { date: updatedAt.toLocaleDateString(language, { year: "numeric", month: "long", day: "numeric" }) })}
      </p>

      {sections.map(([title, paragraphs]) => (
        <section key={title}>
          <h2>{t(title)}</h2>
          {paragraphs.map((paragraph) => <p key={paragraph}>{t(paragraph)}</p>)}
        </section>
      ))}

      <section>
        <h2>{t("pv.contact.t")}</h2>
        <p>{beforeLink}<a href={repo} target="_blank" rel="noopener noreferrer">{link}</a>{afterLink}</p>
      </section>
    </div>
  );
}
