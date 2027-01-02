// Helpers for select / enclosure options in the form designer.
//
// An option is { value, label } as before. The designer now also gives every
// option a stable `id` that never changes when the option is renamed or
// reordered. `value` is what gets stored in saved applications, so it stays
// the same unless the designer explicitly changes it. Forms saved before this
// change have options without ids; they get one the first time the field is
// opened in the designer, and nothing else about them changes.

let counter = 0;

export const newOptionId = () => {
  counter += 1;
  const random = Math.random().toString(36).slice(2, 8);
  return `opt_${Date.now().toString(36)}${counter.toString(36)}${random}`;
};

/** Returns the options with an `id` on each one (existing ids are kept). */
export const ensureOptionIds = (options) =>
  (Array.isArray(options) ? options : []).map((opt) =>
    opt && opt.id ? opt : { ...opt, id: newOptionId() },
  );

const norm = (v) => String(v ?? "").trim().toLowerCase();

/**
 * Checks an option list. Returns an error message, or null when it is fine.
 * Values must be non-empty and unique (ignoring case and surrounding spaces),
 * and may not contain the reserved word "withhold".
 */
export const validateOptions = (options) => {
  const seen = new Map();
  for (const opt of options || []) {
    const value = String(opt?.value ?? "").trim();
    const label = String(opt?.label ?? "").trim();
    if (!value || !label) return "Every option needs a name.";
    if (value.toLowerCase().includes("withhold") || label.toLowerCase().includes("withhold"))
      return "Options cannot include 'withhold'.";
    const key = norm(value);
    if (seen.has(key))
      return `"${value}" is used more than once. Each option must be unique.`;
    seen.set(key, true);
  }
  return null;
};

/**
 * Works out which option values were renamed or removed by comparing the
 * options the designer opened with the ones it is saving. Options are matched
 * by `id`, so reordering, inserting or deleting an option in the middle of the
 * list cannot shift the match onto a different option.
 *
 * valueMapping: { oldValue: newValue } for options whose stored value changed.
 * removedValues: values of options that no longer exist.
 */
export const buildValueMapping = (oldOptions, newOptions) => {
  const valueMapping = {};
  const removedValues = [];
  const newById = new Map(
    (newOptions || []).filter((o) => o && o.id).map((o) => [o.id, o]),
  );
  for (const oldOpt of oldOptions || []) {
    if (!oldOpt) continue;
    const match = oldOpt.id ? newById.get(oldOpt.id) : undefined;
    if (!match) {
      removedValues.push(oldOpt.value);
    } else if (match.value !== oldOpt.value) {
      valueMapping[oldOpt.value] = match.value;
    }
  }
  return { valueMapping, removedValues };
};

/**
 * Turns "A;B;C" into new options, skipping blanks and any name that already
 * exists in `existing` (or repeats inside the text). Returns the new options
 * and the names that were skipped as duplicates.
 */
export const parseBulkOptions = (text, existing = []) => {
  const taken = new Set((existing || []).map((o) => norm(o.value)));
  const added = [];
  const skipped = [];
  for (const piece of String(text || "").split(";")) {
    const cleaned = piece.trim();
    if (!cleaned) continue;
    const key = norm(cleaned);
    if (taken.has(key)) {
      skipped.push(cleaned);
      continue;
    }
    taken.add(key);
    added.push({ id: newOptionId(), value: cleaned, label: cleaned });
  }
  return { added, skipped };
};

const isPlainObject = (v) =>
  v !== null && typeof v === "object" && !Array.isArray(v);

/**
 * Walks a whole form definition (sections, fields, follow-up fields and their
 * nested fields) and gives an `id` to every option that does not have one yet.
 * Options inside `options` lists and inside `dependentOptions` are covered.
 * Nothing else is touched, and existing ids are never replaced.
 *
 * Returns { result, added } where `added` is the number of ids created. The
 * input is not modified.
 */
export const ensureOptionIdsDeep = (node) => {
  let added = 0;

  const withIds = (list) =>
    list.map((opt) => {
      if (isPlainObject(opt) && !opt.id) {
        added += 1;
        return { ...opt, id: newOptionId() };
      }
      return opt;
    });

  const walk = (value, key) => {
    if (Array.isArray(value)) {
      const base = key === "options" ? withIds(value) : value;
      return base.map((item) => walk(item));
    }
    if (isPlainObject(value)) {
      const out = {};
      for (const [k, v] of Object.entries(value)) {
        if (k === "dependentOptions" && isPlainObject(v)) {
          const dep = {};
          for (const [depKey, depList] of Object.entries(v)) {
            dep[depKey] = Array.isArray(depList) ? withIds(depList) : depList;
          }
          out[k] = dep;
        } else {
          out[k] = walk(v, k);
        }
      }
      return out;
    }
    return value;
  };

  return { result: walk(node), added };
};
