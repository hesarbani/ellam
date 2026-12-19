"""Collect explicit image references without fetching remote resources."""
from urllib.parse import urlsplit


def business_images(value):
    images = []
    for item in (value[:100] if isinstance(value, list) else [value]):
        if isinstance(item, dict):
            kinds = item.get('@type', [])
            kinds = [kinds] if isinstance(kinds, str) else kinds
            if not isinstance(kinds, list) or not any(
                    isinstance(k, str) and k.lower().rsplit('/', 1)[-1] == 'imageobject' for k in kinds):
                continue
            fields = [item[k] for k in ('url', 'contentUrl') if k in item]
            if not fields or any(field != fields[0] for field in fields):
                continue
            item = fields[0]
        if (not isinstance(item, str) or not 1 <= len(item) <= 1000 or '\\' in item
                or any(c.isspace() or ord(c) < 32 or ord(c) == 127 for c in item)):
            continue
        try:
            url = urlsplit(item)
            if (url.scheme not in ('http', 'https') or not url.hostname or url.username is not None
                    or url.password is not None or url.port == 0):
                continue
        except ValueError:
            continue
        if item not in images:
            images.append(item)
            if len(images) == 12:
                break
    return {'image_urls': images, 'image_url': images[0] if images else ''}
