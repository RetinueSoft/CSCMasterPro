// Fill engine: applies a field map (docs/architecture.md section 6) to the current page.
// Injected into the portal tab with chrome.scripting.executeScript. It only sets field
// values; it never touches CAPTCHA/OTP fields and never clicks Submit or Pay.
// Returns { filled: [...keys], missing: [...keys] } and outlines missing fields in red.
function cscproFillPage(fieldMap, values) {
  const result = { filled: [], missing: [] };

  const setNativeValue = (el, value) => {
    // Use the prototype setter so React/Angular-style pages notice the change.
    const proto = Object.getPrototypeOf(el);
    const setter = Object.getOwnPropertyDescriptor(proto, "value")?.set;
    setter ? setter.call(el, value) : (el.value = value);
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
    el.dispatchEvent(new Event("blur", { bubbles: true }));
  };

  const formatDate = (iso, format) => {
    // iso: yyyy-MM-dd from the profile
    const [y, m, d] = iso.split("-");
    return (format || "dd/MM/yyyy").replace("yyyy", y).replace("MM", m).replace("dd", d);
  };

  for (const field of fieldMap.fields) {
    const el = document.querySelector(field.selector);
    let value = values[field.from];
    if (!el || value === undefined || value === null || value === "") {
      result.missing.push(field.from);
      if (el) el.style.outline = "2px solid #dc2626";
      continue;
    }
    if (field.values) value = field.values[value] ?? value;

    switch (field.kind) {
      case "date":
        setNativeValue(el, formatDate(value, field.format));
        break;
      case "select": {
        const option = [...el.options].find(
          (o) => o.value === value || o.text.trim().toLowerCase() === String(value).toLowerCase());
        if (!option) { result.missing.push(field.from); el.style.outline = "2px solid #dc2626"; continue; }
        setNativeValue(el, option.value);
        break;
      }
      case "radio": {
        const radio = document.querySelector(`${field.selector}[value="${CSS.escape(value)}"]`);
        if (!radio) { result.missing.push(field.from); continue; }
        radio.click();
        break;
      }
      case "checkbox":
        if (el.checked !== Boolean(value)) el.click();
        break;
      default:
        setNativeValue(el, String(value));
    }
    el.style.outline = "2px solid #16a34a";
    result.filled.push(field.from);
  }
  return result;
}
