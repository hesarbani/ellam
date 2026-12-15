"""Parse explicitly identified phone widgets without network or persistence."""

from .extraction import normalize_phone

_MAX_WIDGETS = 100


def parse_phone_widgets(document: object) -> list[str]:
    """Return distinct valid phone values from recognized CALL_PHONE widgets.

    The value must be in ``widget_list[].data.value`` and the corresponding
    ``data.action.type`` must be ``CALL_PHONE``. Unknown response structures
    fail closed; no phone numbers are inferred from titles or payloads.
    """
    if not isinstance(document, dict) or not isinstance(document.get("widget_list"), list):
        raise ValueError("Unrecognized contact response")
    widgets = document["widget_list"]
    if len(widgets) > _MAX_WIDGETS:
        raise ValueError("Too many contact widgets")
    phones: list[str] = []
    seen: set[str] = set()
    for widget in widgets:
        if not isinstance(widget, dict) or not isinstance(widget.get("data"), dict):
            continue
        data = widget["data"]
        action = data.get("action")
        # A response can also include notices or other widgets without an
        # action. They must never be treated as evidence of a phone number.
        if not isinstance(action, dict) or not isinstance(action.get("type"), str):
            continue
        if action["type"] != "CALL_PHONE":
            continue
        value = data.get("value")
        phone = normalize_phone(value) if isinstance(value, str) else None
        if phone is None:
            raise ValueError("Invalid phone widget")
        if phone not in seen:
            seen.add(phone)
            phones.append(phone)
    return phones
