"""Offline demonstration: JSON from stdin to JSON on stdout."""
import json
import sys
from .extraction import extract_observation
from .crawler import fetch_authorized_html_response
from .links import discover_links, discover_category_listing_links
from .categories import discover_category_paths
from .ai_content import prepare_ai_content
from .sitemap import fetch_sitemap_batch
from .structured_entities import extract_structured_entities, _Scripts
from .structure_sample import prepare_structure_sample, prepare_jsonld_structure_sample
from .profile_css import execute_css
from .profile_links import execute_link_rules

MAX_INPUT_BYTES = 6_500_000


def _text(payload: dict, name: str) -> str:
    value = payload.get(name)
    if not isinstance(value, str):
        raise ValueError(f"{name} must be a string")
    return value


def main() -> int:
    try:
        raw = sys.stdin.buffer.read(MAX_INPUT_BYTES + 1)
        if len(raw) > MAX_INPUT_BYTES:
            raise ValueError("Input exceeds size limit")
        payload = json.loads(raw)
        if not isinstance(payload, dict):
            raise ValueError("Input must be a JSON object")
        mode = payload.get("mode", "extract")
        if mode not in ("extract", "fetch", "sitemap_batch"):
            raise ValueError("mode must be extract, fetch or sitemap_batch")
        source_url = _text(payload, "source_url")
        if mode == "sitemap_batch":
            result = fetch_sitemap_batch(
                source_url, {_text(payload, "allowed_host")}, payload.get("approved") is True,
                offset=payload.get("offset", 0), expected_sha256=payload.get("expected_sha256"),
                batch_size=payload.get("batch_size", 200),
                max_document_bytes=payload.get("max_document_bytes", 1_000_000))
            json.dump(result, sys.stdout, ensure_ascii=False)
            sys.stdout.write("\n")
            return 0
        if mode == "fetch":
            html, http_status, content_type = fetch_authorized_html_response(source_url, {_text(payload, "allowed_host")}, payload.get("approved") is True, bearer_token=payload.get("bearer_token"))
        else:
            html = _text(payload, "html")
        result = extract_observation(html, source_url)
        if mode == "fetch" and payload.get("save_public_snapshot") is True and not payload.get("bearer_token"):
            import gzip
            import base64
            raw_html = html.encode("utf-8")
            if len(raw_html) <= 900_000:
                result["public_snapshot"] = base64.b64encode(gzip.compress(raw_html, compresslevel=2)).decode("ascii")
        if mode == "fetch":
            result["http_status"] = http_status
            result["content_type"] = content_type
        result["structured_entities"] = extract_structured_entities(html, source_url)
        if isinstance(payload.get("approved_profile_rules"), str):
            result["profile_css_values"] = execute_css(html, payload["approved_profile_rules"], source_url)
            result["profile_link_values"] = execute_link_rules(html, payload["approved_profile_rules"], source_url)
            scripts = _Scripts()
            scripts.feed(html)
            result["profile_json_documents"] = scripts.scripts[:20]
        paths = discover_category_paths(html, source_url)
        result["category_paths"] = paths or result.get("category_paths", [])
        if paths:
            names = dict.fromkeys(item['name'] for path in paths for item in path)
            result['category_evidence'].extend({'name': name, 'kind': 'breadcrumb'} for name in names)
        # Deliberately opt-in: outputting content is not permission to send it
        # to an external AI provider; that policy belongs to the caller.
        if payload.get("include_ai_content") is True:
            result["ai_content"] = prepare_ai_content(html)
        if payload.get("include_structure_sample") is True:
            result["structure_sample"] = prepare_structure_sample(html)
            result["jsonld_structure_sample"] = prepare_jsonld_structure_sample(html)
        if mode == "fetch" or payload.get("offline_links") is True:
            result["links"] = discover_links(
                html, source_url, limit=None if payload.get("include_all_links") is True else 50)
            result["category_listing_links"] = discover_category_listing_links(html, source_url)
        output = json.dumps(result, ensure_ascii=False)
        # A misconfigured upstream might reflect Authorization in page content.
        # Do not pass reflected credentials to callers, persistence or logs.
        token = payload.get("bearer_token") if mode == "fetch" else None
        if isinstance(token, str) and token and token in output:
            raise ValueError("Source response contains credential material")
        sys.stdout.write(output + "\n")
        return 0
    except (ValueError, KeyError, TypeError, json.JSONDecodeError) as exc:
        error = {"error": str(exc)}
        if getattr(exc, "retry_seconds", None):
            error["retry_seconds"] = exc.retry_seconds
        json.dump(error, sys.stderr, ensure_ascii=False)
        sys.stderr.write("\n")
        return 1


if __name__ == "__main__":
    # JSON exchanged over pipes must round-trip Persian even on Windows hosts
    # whose active ANSI code page cannot represent it.
    for stream in (sys.stdin, sys.stdout, sys.stderr):
        stream.reconfigure(encoding="utf-8")
    raise SystemExit(main())
