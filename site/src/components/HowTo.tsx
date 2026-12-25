import { t } from "../i18n";

const Keys = ({ keys }: { keys: string }) => <span className="keys" dir="ltr"><kbd>{keys}</kbd></span>;

/** How the search works, in three steps. */
export default function HowTo() {
  return (
    <ol className="how-to">
      <li><span className="keys"><i /></span>{t("h.1")}</li>
      <li><Keys keys={t("h.space")} />{t("h.2")}</li>
      <li><Keys keys="Enter" />{t("h.3")}</li>
    </ol>
  );
}
