/** What a file is, as the app sorts them. */
export type Kind = "folder" | "document" | "picture" | "video" | "audio" | "archive" | "code" | "app";
export type Picture = "lake" | "sunset" | "receipt" | "sign" | "meadow" | "boat" | "night";
export type File = {
  /** Its folder, below somebody's own. */
  name: string; folder: string; kind: Kind; size: number;
  /** When it was changed: this many hours before this morning. */
  hours: number;
  text?: string; picture?: Picture;
  /** The words that can be read in a picture. */
  words?: string;
};

const KB = 1024, MB = 1024 * KB;
const file = (path: string, kind: Kind, size: number, hours: number, more: Partial<File> = {}): File => {
  const at = path.lastIndexOf("/");
  return { name: path.slice(at + 1), folder: path.slice(0, Math.max(0, at)), kind, size, hours, ...more };
};
const text = (path: string, hours: number, content: string, kind: Kind = "document") => file(path, kind, content.length, hours, { text: content });

/** The files of a computer that nobody has. "Backup" is another drive, "Studio" is on the network and "Cloud" is a cloud app's folder. */
export const files: File[] = [
  text("Documents/Taxes/Invoice 2026-03 Lindner.txt", 0, "Invoice 2026-03\nLindner & Sons, Harbour Street 12\n\n14 oak boards, planed   420.00\nDelivery                 35.00\nTotal                   455.00\n\nPayable within 14 days. Thank you for your order.\n"),
  text("Documents/Taxes/Invoice 2026-02 Lindner.txt", 24, "Invoice 2026-02\nLindner & Sons, Harbour Street 12\n\n6 pine boards           177.50\nDelivery                 35.00\nTotal                   212.50\n"),
  text("Documents/Taxes/Invoices overview.csv", 30, "Month,Total\nJanuary,180.00\nFebruary,212.50\nMarch,455.00\n"),
  file("Pictures/Invoice photo.png", "picture", 340 * KB, 50, { picture: "receipt", words: "invoice plumber kitchen tap total 86.00 paid" }),
  text("Projects/weather-station/src/invoice_mail.py", 24 * 5, "def send(invoice):\n    \"\"\"Mails an invoice as a PDF file.\"\"\"\n    message = Message(to=invoice.customer)\n    message.attach(invoice.pdf())\n    message.send()\n", "code"),
  file("Downloads/invoice-app-setup.exe", "app", 11.4 * MB, 24 * 8),
  file("Pictures/2026 Lake trip", "folder", 0, 24 * 19),
  file("Pictures/2026 Lake trip/Lake in the morning.png", "picture", 2.1 * MB, 24 * 20, { picture: "lake" }),
  file("Pictures/2026 Lake trip/Sunset from the boat.png", "picture", 2.9 * MB, 24 * 20 + 3, { picture: "sunset" }),
  file("Downloads/Lake in the morning (1).png", "picture", 2.1 * MB, 24 * 7, { picture: "lake" }),
  file("Videos/Lake trip, all of it.mp4", "video", 1.6 * 1024 * MB, 24 * 19),
  file("Videos/Birthday.mov", "video", 640 * MB, 24 * 90),
  file("Music/Ada Moreau - Slow Tide.mp3", "audio", 5.1 * MB, 24 * 200),
  file("Music/Ada Moreau - Lake Songs", "folder", 0, 24 * 200),
  file("Downloads/fonts.zip", "archive", 2.2 * MB, 24 * 9),
  file("Pictures/Ferry timetable.png", "picture", 780 * KB, 24 * 18, { picture: "sign", words: "ferry timetable lake crossing 8:15 10:45 14:30 harbour pier 2" }),
  text("Documents/Garden/Planting plan spring.md", 60, "# Planting plan\n\nRow 1: peas and carrots\nRow 2: onions\nRow 3: beans, after the last frost\n"),
  text("Documents/Letters/Letter to the landlord.txt", 24 * 12, "Dear Ms Okafor,\n\nthe heating in the hall has been cold since Monday. Could you send somebody this week?\n\nThank you\n"),
  text("Documents/Recipes/Sourdough bread.txt", 24 * 40, "500 g flour\n350 g water\n100 g starter\n10 g salt\n\nFold it four times, then leave it in the cold overnight.\n"),
  file("Documents/Rental agreement.pdf", "document", 412 * KB, 24 * 400, { text: "Rental agreement\n\nThis agreement is about the flat at Harbour Street 40, second floor.\nThe deposit is two months of rent and is kept in a separate account.\n" }),
  file("Documents/Insurance letter.pdf", "document", 96 * KB, 24 * 75, { text: "Your home insurance\n\nThank you for your message. Your policy now also covers the bicycle.\n" }),
  file("Documents/Taxes", "folder", 0, 0),
  file("Documents/Report 2025 final.docx", "document", 88 * KB, 24 * 330, { text: "Yearly report 2025\n\nThe workshop was open on 212 days. Most visitors came in July.\n" }),
  file("Documents/Report 2026 draft.docx", "document", 61 * KB, 3, { text: "Yearly report 2026\n\nDraft. The numbers for December are still missing.\n" }),
  file("Projects/weather-station", "folder", 0, 3),
  text("Projects/weather-station/readme.md", 5, "# Weather station\n\nMeasures the temperature every minute.\n"),
  text("Projects/weather-station/src/main.py", 3, "import time\n\n\ndef read_sensor(port):\n    \"\"\"Returns the temperature in degrees.\"\"\"\n    return port.read(2) / 16\n\n\nwhile True:\n    print(read_sensor(PORT))\n    time.sleep(60)\n", "code"),
  file("Pictures/2026 Lake trip/IMG_4821.jpg", "picture", 3.1 * MB, 24 * 20 + 5, { picture: "meadow" }),
  file("Pictures/2026 Lake trip/IMG_4822.jpg", "picture", 3.3 * MB, 24 * 20 + 6, { picture: "boat" }),
  file("Pictures/2026 Lake trip/IMG_4823.jpg", "picture", 2.8 * MB, 24 * 20 + 7, { picture: "night" }),
  text("Documents/Packing list.txt", 24 * 21, "Tent\nLamp\nRain jackets\nThe good coffee\n"),
  file("Backup/2025/Photos 2025.zip", "archive", 7.8 * 1024 * MB, 24 * 350),
  file("Backup/2025/Letters 2025.zip", "archive", 14 * MB, 24 * 350),
  text("Backup/Read me first.txt", 24 * 350, "Copies from the old computer. Checked in January.\n"),
  file("Studio/Price list.xlsx", "document", 48 * KB, 24 * 6, { text: "Oak board, planed    30.00\nPine board           29.58\nDelivery             35.00\n" }),
  file("Studio/Plans/Kitchen shelf.pdf", "document", 1.2 * MB, 24 * 6, { text: "Kitchen shelf\n\nThree boards, oak, 120 by 24 cm.\n" }),
  file("Cloud/Shared photos/Harbour.jpg", "picture", 2.4 * MB, 24 * 33, { picture: "boat" }),
  text("Cloud/Shopping list.md", 26, "- Bread flour\n- Light bulbs\n- Stamps\n"),
];

export const pathOf = (file: File) => (file.folder ? `${file.folder}/${file.name}` : file.name);

const morning = new Date();
morning.setHours(9, 41, 0, 0);
export const changed = (file: File) => new Date(morning.getTime() - file.hours * 3_600_000);

/** The drives, which are not in somebody's own folder. */
const drives = ["Backup", "Studio", "Cloud"];

/** Every folder that has something in it is there too, as new as the newest thing in it. */
const known = new Set(files.filter((file) => file.kind === "folder").map(pathOf));
for (const { folder } of [...files]) {
  const parts = folder.split("/");
  for (let n = 1; n <= parts.length; n++) {
    const path = parts.slice(0, n).join("/");
    if (!path || known.has(path)) continue;
    known.add(path);
    const inside = files.filter((file) => file.kind !== "folder" && `${file.folder}/`.startsWith(`${path}/`));
    files.push({ name: parts[n - 1], folder: parts.slice(0, n - 1).join("/"), kind: "folder", size: 0, hours: Math.min(...inside.map((file) => file.hours)) });
  }
}

export const sizeIn = (folder: string) => files.reduce((sum, file) => sum + (`${file.folder}/`.startsWith(`${folder}/`) ? file.size : 0), 0);

/** What is in a folder, the folders first. The drives have places of their own. */
export const inFolder = (folder: string) => files.filter((file) => file.folder === folder && !(folder === "" && drives.includes(file.name)))
  .sort((a, b) => Number(b.kind === "folder") - Number(a.kind === "folder") || a.name.localeCompare(b.name));
