// The Files page module: copy to the clipboard, and select a field when the clipboard is not available.

export async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}

export function selectField(id) {
  const field = document.getElementById(id);
  if (field) {
    field.focus();
    field.select();
  }
}
