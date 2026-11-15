#!/usr/bin/env python3
"""
Planitario - popularité des objets du ciel profond d'après les consultations de Wikipédia.

Pour chaque désignation (M 1-110, NGC 1-7840, IC 1-5386, Sh2-1-313, Barnard 1-370, Abell 1-86, Arp 1-338,
Caldwell 1-109, Melotte 1-245, Collinder 1-471), le script demande à Wikipédia (en anglais) quelle page lui
correspond (les redirections « NGC 224 » -> « Andromeda Galaxy » sont suivies), puis additionne les
consultations de cette page sur les 12 derniers mois (API publique Wikimedia Pageviews).

Résultat : Data/popularity.csv.gz (clé normalisée ; consultations ; titre de la page).
À ajouter au projet avec l'action de génération « Ressource incorporée » (comme starcatalog.gz).

Utilisation (Python 3.8+, aucune bibliothèque à installer) :
    python build_popularity.py
Durée : 10 à 20 minutes selon la connexion. Le script peut être relancé : il reprend là où il s'était arrêté.

Les API Wikimedia demandent un User-Agent permettant de contacter l'auteur des requêtes : renseigne CONTACT
ci-dessous (adresse e-mail ou page web) avant de lancer le script.
"""
import concurrent.futures
import datetime
import gzip
import json
import os
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

CONTACT = "kope2008@gmail.com"   # <- ton adresse e-mail ou une page web (exigé par la politique des API Wikimedia)

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "popularity.csv.gz")
CACHE = os.path.join(HERE, "popularity_cache.json")
WIKI_API = "https://en.wikipedia.org/w/api.php"
PAGEVIEWS = "https://wikimedia.org/api/rest_v1/metrics/pageviews/per-article/en.wikipedia/all-access/user/{}/monthly/{}/{}"
THREADS = 6

# (préfixe de la clé Planitario, modèle du titre Wikipédia, dernier numéro)
CATALOGS = [
    ("M", "Messier {}", 110),
    ("NGC", "NGC {}", 7840),
    ("IC", "IC {}", 5386),
    ("SH2", "Sh2-{}", 313),
    ("B", "Barnard {}", 370),
    ("ABELL", "Abell {}", 86),
    ("ARP", "Arp {}", 338),
    ("C", "Caldwell {}", 109),
    ("MEL", "Melotte {}", 245),
    ("CR", "Collinder {}", 471),
]

# Une page partagée par beaucoup de désignations est une liste ou un groupe : ignorée
MAX_SHARED = 5


def user_agent():
    contact = CONTACT.strip() or "contact non renseigné"
    return f"Planitario-popularity/1.0 (plugin NINA ; {contact}) Python-urllib"


def get_json(url, retries=4):
    for attempt in range(retries):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": user_agent(), "Accept": "application/json"})
            with urllib.request.urlopen(req, timeout=30) as r:
                return json.loads(r.read().decode("utf-8"))
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return None
            if e.code == 429 or e.code >= 500:
                time.sleep(2 + attempt * 3)
                continue
            raise
        except (urllib.error.URLError, TimeoutError):
            time.sleep(2 + attempt * 3)
    return None


def load_cache():
    if os.path.exists(CACHE):
        with open(CACHE, encoding="utf-8") as f:
            return json.load(f)
    return {"titles": {}, "views": {}}


def save_cache(cache):
    tmp = CACHE + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(cache, f)
    os.replace(tmp, CACHE)


def resolve_titles(cache):
    """Désignation -> titre de la page Wikipédia (après redirections), ou '' si pas de page."""
    todo = []
    for key, pattern, last in CATALOGS:
        for n in range(1, last + 1):
            title = pattern.format(n)
            if title not in cache["titles"]:
                todo.append(title)
    print(f"Pages à rechercher : {len(todo)}")
    for i in range(0, len(todo), 50):
        batch = todo[i:i + 50]
        params = {"action": "query", "format": "json", "redirects": 1, "titles": "|".join(batch)}
        data = get_json(WIKI_API + "?" + urllib.parse.urlencode(params))
        if data is None:
            continue
        q = data.get("query", {})
        norm = {n["from"]: n["to"] for n in q.get("normalized", [])}
        redir = {r["from"]: (r["to"], r.get("tofragment")) for r in q.get("redirects", [])}
        pages = {p["title"]: p for p in q.get("pages", {}).values()}
        for t in batch:
            t1 = norm.get(t, t)
            target, fragment = redir.get(t1, (t1, None))
            page = pages.get(target)
            ok = page is not None and "missing" not in page and "invalid" not in page
            # Redirection vers une section d'une liste, ou vers une liste : pas une page d'objet
            if ok and (fragment or target.startswith("List of") or target.startswith("Lists of")):
                ok = False
            cache["titles"][t] = target if ok else ""
        if (i // 50) % 20 == 0:
            save_cache(cache)
            print(f"  {min(i + 50, len(todo))}/{len(todo)}")
        time.sleep(0.2)
    save_cache(cache)


def fetch_views(cache):
    end = datetime.date.today().replace(day=1)
    start = (end - datetime.timedelta(days=365)).replace(day=1)
    s, e = start.strftime("%Y%m%d00"), (end - datetime.timedelta(days=1)).strftime("%Y%m%d00")
    titles = sorted({t for t in cache["titles"].values() if t and t not in cache["views"]})
    print(f"Pages dont on compte les consultations : {len(titles)} (du {start} au {end})")

    def one(title):
        url = PAGEVIEWS.format(urllib.parse.quote(title.replace(" ", "_"), safe=""), s, e)
        data = get_json(url)
        total = sum(item.get("views", 0) for item in data.get("items", [])) if data else 0
        return title, total

    done = 0
    with concurrent.futures.ThreadPoolExecutor(THREADS) as pool:
        for title, total in pool.map(one, titles):
            cache["views"][title] = total
            done += 1
            if done % 200 == 0:
                save_cache(cache)
                print(f"  {done}/{len(titles)}")
    save_cache(cache)


def write_output(cache):
    by_title = {}
    for key, pattern, last in CATALOGS:
        for n in range(1, last + 1):
            t = cache["titles"].get(pattern.format(n), "")
            if t:
                by_title.setdefault(t, []).append(f"{key}{n}")
    rows = []
    for title, keys in by_title.items():
        if len(keys) > MAX_SHARED:
            continue
        views = cache["views"].get(title, 0)
        if views <= 0:
            continue
        for k in keys:
            rows.append((k, views, title))
    rows.sort(key=lambda r: -r[1])
    with gzip.open(OUT, "wt", encoding="utf-8", newline="\n") as f:
        f.write(f"# Consultations de Wikipédia (en) sur 12 mois, générées le {datetime.date.today()}\n")
        for k, v, t in rows:
            f.write(f"{k};{v};{t.replace(';', ',')}\n")
    print(f"\n{len(rows)} désignations écrites dans {OUT}")
    print("Les 15 plus consultées :")
    seen = set()
    for k, v, t in rows:
        if t in seen:
            continue
        seen.add(t)
        print(f"  {v:>10,}  {t}  ({k})")
        if len(seen) >= 15:
            break


def main():
    if not CONTACT.strip():
        print("Renseigne d'abord CONTACT en haut du script (exigé par la politique des API Wikimedia).")
        sys.exit(1)
    cache = load_cache()
    resolve_titles(cache)
    fetch_views(cache)
    write_output(cache)


if __name__ == "__main__":
    main()
