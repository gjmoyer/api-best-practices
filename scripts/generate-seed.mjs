// Generates seed/upstream-persons.json deterministically.
// Synthetic data only. Do not add real personal data.
import { mkdirSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const outPath = resolve(here, "../seed/upstream-persons.json");

let state = 0x5eed1234;
function rand() {
  state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
  return state / 0x100000000;
}
function pick(items) {
  return items[Math.floor(rand() * items.length)];
}
function int(min, max) {
  return min + Math.floor(rand() * (max - min + 1));
}
function epoch(year, month, day) {
  return Math.floor(Date.UTC(year, month - 1, day) / 1000);
}
function mmddyyyy(year, month, day) {
  return `${String(month).padStart(2, "0")}/${String(day).padStart(2, "0")}/${year}`;
}
function dateValue(year, month, day, asString) {
  return asString ? mmddyyyy(year, month, day) : epoch(year, month, day);
}
function randomDate(minYear, maxYear) {
  const year = int(minYear, maxYear);
  const month = int(1, 12);
  const day = int(1, 28);
  return { year, month, day };
}
function addYears(date, years) {
  return { year: date.year + years, month: date.month, day: date.day };
}

const firstNames = [
  "Avery", "Jordan", "Marlene", "Theo", "Nadia", "Caleb", "Iris", "Luis",
  "Priya", "Devon", "Elena", "Marcus", "Sofia", "Grant", "Hana", "Owen",
  "Rosa", "Elliot", "Maya", "Victor", "Leila", "Noah", "Camille", "Andre",
  "Tessa", "Miles", "Ruth", "Kai", "Delia", "Simon", "June", "Rafael",
  "Ingrid", "Malik", "Clara", "Jonah", "Esme", "Felix", "Nora", "Cyrus"
];
const lastNames = [
  "Castillo", "Nguyen", "Brooks", "Alvarez", "Kim", "Patel", "Dawson",
  "Fischer", "Okafor", "Silva", "Hargrove", "Ibrahim", "Mercer", "Sato",
  "Bennett", "Rivas", "Coleman", "Haddad", "Lindqvist", "Moreau",
  "Sullivan", "Tanaka", "Vargas", "Whitfield", "Young", "Zimmerman",
  "Adebayo", "Brennan", "Chen", "Dupont", "Elliott", "Farrell",
  "Garcia", "Hassan", "Ivanova", "Jensen", "Kowalski", "Lopez", "Mensah", "Novak"
];
const middleInitials = ["A", "B", "C", "D", "E", "G", "H", "J", "K", "L", "M", "N", "P", "R", "S", "T"];
const locations = [
  "Camp Victory", "Al Asad", "Balad", "Fallujah", "Ramadi", "Bagram",
  "Kandahar", "Da Nang", "Phu Cat", "Cam Ranh Bay", "Fort McClellan",
  "Hanford Site", "Nevada Test Site", "Rocky Flats", "Oak Ridge",
  "Gulf Task Force", "Forward Operating Base Falcon", "Ali Al Salem"
];

const records = [];
for (let i = 0; i < 200; i++) {
  const recordId = `A-${String(100001 + i)}`;
  const firstName = pick(firstNames);
  const lastName = pick(lastNames);
  const middleName = rand() < 0.45 ? `${pick(middleInitials)}.` : undefined;

  const dob = randomDate(1945, 1995);
  const dateOfBirth = dateValue(dob.year, dob.month, dob.day, rand() < 0.4);

  const periodCount = int(1, 2);
  const servicePeriods = [];
  const earliestServiceYear = Math.max(1968, dob.year + 18);
  for (let p = 0; p < periodCount; p++) {
    const start = randomDate(earliestServiceYear, 2015);
    const end = addYears(start, int(1, 8));
    const startAsString = rand() < 0.5;
    const endAsString = rand() < 0.5;
    const exposureCount = rand() < 0.15 ? 0 : int(1, 3);
    const exposures = [];
    for (let e = 0; e < exposureCount; e++) {
      const expStartYear = int(start.year, Math.max(start.year, end.year - 1));
      const expEndYear = int(expStartYear, end.year);
      const expStart = { year: expStartYear, month: int(1, 12), day: int(1, 28) };
      const expEnd = { year: expEndYear, month: int(1, 12), day: int(1, 28) };
      if (expEnd.year === expStart.year && (expEnd.month < expStart.month || (expEnd.month === expStart.month && expEnd.day < expStart.day))) {
        expEnd.month = expStart.month;
        expEnd.day = expStart.day;
      }
      exposures.push({
        typeCode: int(1, 5),
        location: pick(locations),
        startDate: dateValue(expStart.year, expStart.month, expStart.day, rand() < 0.3),
        endDate: dateValue(expEnd.year, expEnd.month, expEnd.day, rand() < 0.3),
        confidenceCode: int(1, 3)
      });
    }
    servicePeriods.push({
      startDate: dateValue(start.year, start.month, start.day, startAsString),
      endDate: dateValue(end.year, end.month, end.day, endAsString),
      exposures
    });
  }

  records.push({
    recordId,
    firstName,
    ...(middleName ? { middleName } : {}),
    lastName,
    dateOfBirth,
    servicePeriods,
    recordStatus: rand() < 0.9 ? 1 : 2
  });
}

mkdirSync(dirname(outPath), { recursive: true });
writeFileSync(outPath, JSON.stringify({ schemaVersion: "1.0", records }, null, 2) + "\n");
console.log(`Wrote ${records.length} synthetic records to ${outPath}`);
