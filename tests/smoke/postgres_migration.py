"""Compare the populated source and restored target of a local PostgreSQL rehearsal."""

import argparse
import hashlib
import json
import re
import subprocess


CATALOG = """
SELECT jsonb_build_object(
  'extensions', (SELECT jsonb_object_agg(extname, extversion) FROM pg_extension),
  'roles', (SELECT jsonb_object_agg(rolname, jsonb_build_array(rolsuper, rolinherit, rolcreaterole,
      rolcreatedb, rolcanlogin, rolreplication, rolbypassrls))
    FROM pg_roles WHERE rolname IN ('ledgerlens_owner', 'ledgerlens_migrator', 'ledgerlens_runtime')),
  'database', (SELECT jsonb_build_array(pg_get_userbyid(datdba), datacl)
    FROM pg_database WHERE datname = current_database()),
  'schema', (SELECT jsonb_build_array(pg_get_userbyid(nspowner), nspacl)
    FROM pg_namespace WHERE nspname = 'public'),
  'objects', (SELECT jsonb_object_agg(c.relname, jsonb_build_array(c.relkind, pg_get_userbyid(c.relowner), c.relacl))
    FROM pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace WHERE n.nspname = 'public'),
  'constraints', (SELECT jsonb_object_agg(t.relname || '.' || c.conname,
      jsonb_build_array(c.convalidated, pg_get_constraintdef(c.oid)))
    FROM pg_constraint AS c JOIN pg_class AS t ON t.oid = c.conrelid
    JOIN pg_namespace AS n ON n.oid = t.relnamespace WHERE n.nspname = 'public'),
  'indexes', (SELECT jsonb_object_agg(c.relname, jsonb_build_array(i.indisvalid, pg_get_indexdef(c.oid)))
    FROM pg_index AS i JOIN pg_class AS c ON c.oid = i.indexrelid
    JOIN pg_namespace AS n ON n.oid = c.relnamespace WHERE n.nspname = 'public'),
  'triggers', (SELECT jsonb_object_agg(c.relname || '.' || t.tgname,
      jsonb_build_array(t.tgenabled, pg_get_triggerdef(t.oid)))
    FROM pg_trigger AS t JOIN pg_class AS c ON c.oid = t.tgrelid
    JOIN pg_namespace AS n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND NOT t.tgisinternal),
  'functions', (SELECT jsonb_object_agg(p.oid::regprocedure::text,
      jsonb_build_array(pg_get_userbyid(p.proowner), p.proacl, pg_get_functiondef(p.oid)))
    FROM pg_proc AS p JOIN pg_namespace AS n ON n.oid = p.pronamespace
    WHERE n.nspname = 'public' AND p.prokind IN ('f', 'p'))
)::text;
"""

LOCALE = """
SELECT jsonb_build_object('version', current_setting('server_version_num'), 'encoding', pg_encoding_to_char(encoding),
  'provider', datlocprovider, 'collate', datcollate, 'ctype', datctype,
  'recordedVersion', datcollversion, 'actualVersion', pg_database_collation_actual_version(oid),
  'sort', (SELECT array_agg(value ORDER BY value) FROM
    unnest(ARRAY['a', 'A', 'C', 'ç', 'i', 'I', 'İ', 'ı', 'z', 'Z']) AS sample(value)),
  'caseDistinct', 'i' <> 'I' AND 'i' <> 'İ' AND 'I' <> 'ı',
  'normalizesUnicode', normalize(U&'I\\0307', NFC) = 'İ')::text
FROM pg_database WHERE datname = current_database();
"""

MFA = """
WITH enrolled AS (
  SELECT "Id" FROM public."AspNetUsers" WHERE "TwoFactorEnabled"
)
SELECT jsonb_build_object(
  'enrolled', (SELECT count(*) FROM enrolled),
  'authenticatorKeys', count(*) FILTER (WHERE "LoginProvider" = '[AspNetUserStore]'
    AND "Name" = 'AuthenticatorKey' AND "Value" <> ''),
  'acceptedSteps', count(*) FILTER (WHERE "LoginProvider" = 'LedgerLens'
    AND "Name" = 'LastAuthenticatorStep' AND "Value" ~ '^[0-9]+$'),
  'protectedRecoverySets', count(*) FILTER (WHERE "LoginProvider" = '[AspNetUserStore]'
    AND "Name" = 'RecoveryCodes' AND "Value" ~ '^pbkdf2:[^;]+(;pbkdf2:[^;]+)*$')
)::text
FROM public."AspNetUserTokens" JOIN enrolled ON "UserId" = "Id";
"""

VARCHAR_LITERAL = r"'(?:[^']|'')*'::character varying"
VARCHAR_ARRAY = re.compile(r"\(\(ARRAY\[(" + VARCHAR_LITERAL + r"(?:, " + VARCHAR_LITERAL + r")*)\]\)::text\[\]\)")


def canonicalize_catalog(catalog):
    # pg_dump round-trips a varchar array cast as a text array of cast elements.
    for constraint in catalog["constraints"].values():
        constraint[1] = VARCHAR_ARRAY.sub(
            lambda match: "(ARRAY[" + ", ".join(f"({part})::text"
                                                  for part in re.findall(VARCHAR_LITERAL, match[1])) + "])",
            constraint[1],
        )
    return catalog


def query(project, sql):
    return subprocess.check_output([
        "docker", "compose", "--project-name", project, "exec", "-T", "db",
        "psql", "-XAtq", "--set=ON_ERROR_STOP=1", "--dbname=ledgerlens", "--username=ledgerlens_owner",
        "--command=SET timezone TO 'UTC'; SET datestyle TO 'ISO, YMD';", "--command=" + sql,
    ])


def table_fingerprints(project):
    tables = json.loads(query(project, """
        SELECT jsonb_agg(quote_ident(tablename) ORDER BY tablename COLLATE "C")
        FROM pg_tables WHERE schemaname = 'public';
    """))
    result = {}
    for table in tables:
        rows = query(project, f"""
            SELECT row_to_json(source)::text FROM public.{table} AS source
            ORDER BY convert_to(row_to_json(source)::text, 'UTF8');
        """)
        result[table] = (rows.count(b"\n"), hashlib.sha256(rows).digest())
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source")
    parser.add_argument("target")
    parser.add_argument("--require-mfa", action="store_true",
                        help="Require enrolled synthetic accounts with accepted steps and unused protected codes.")
    options = parser.parse_args()
    projects = (options.source, options.target)
    rehearsal_name = r"ledgerlens-m(?:9|10)-rehearsal-[a-z0-9-]+"
    demo_name = r"ledgerlens-demo-[a-f0-9]{12}"
    if (options.source == options.target
            or not re.fullmatch(rf"(?:{rehearsal_name}|{demo_name})", options.source)
            or not re.fullmatch(rehearsal_name, options.target)):
        parser.error("Specify a disposable demo or rehearsal source and a separate M9 or M10 rehearsal target.")
    source, target = [table_fingerprints(project) for project in projects]
    missing = sorted(set(source) ^ set(target))
    differing = [name for name in source.keys() & target.keys() if source[name] != target[name]]
    if missing or differing:
        raise SystemExit(f"Table verification failed. Missing or extra: {missing}. Changed: {sorted(differing)}.")
    counts = {name.strip('"'): count for name, (count, _) in source.items()}
    if any(counts.get(name, 0) == 0 for name in (
        "AspNetUsers", "Memberships", "ImportBatches", "ReconciliationRuns", "AuditEvents",
    )):
        raise SystemExit("The rehearsal source must contain application and financial history.")
    source_catalog, target_catalog = [canonicalize_catalog(json.loads(query(project, CATALOG))) for project in projects]
    differences = [key for key in source_catalog if source_catalog[key] != target_catalog[key]]
    if differences:
        raise SystemExit(f"Catalog verification failed in: {sorted(differences)}.")
    locales = [json.loads(query(project, LOCALE)) for project in projects]
    for locale in locales:
        if locale["encoding"] != "UTF8" or not locale["caseDistinct"] or not locale["normalizesUnicode"]:
            raise SystemExit("The database failed the UTF-8 and identifier comparison probes.")
    report = {"tableCounts": counts, "sourceLocale": locales[0], "targetLocale": locales[1]}
    if options.require_mfa:
        source_mfa, target_mfa = [json.loads(query(project, MFA)) for project in projects]
        if source_mfa != target_mfa or source_mfa["enrolled"] == 0 or any(
            count != source_mfa["enrolled"] for count in source_mfa.values()
        ):
            raise SystemExit("MFA rehearsal requires matching enrolled accounts with keys, accepted steps and protected codes.")
        report["mfa"] = source_mfa
    print(json.dumps(report, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
