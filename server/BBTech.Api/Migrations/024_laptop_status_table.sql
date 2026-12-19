-- 2.8.0 (speed): the status of each laptop was a view that recomputed EVERY laptop on each read (about 1 to 4 seconds
-- for the Dashboard, Laptop status and Final QC at 12,000 laptops). It is now a table with the same name and columns,
-- kept current by the database itself: a trigger on each source table recomputes the one laptop that changed, inside
-- the same transaction. The rules are unchanged: they stay in the view, now named laptop_work_status_live.
-- Additive for 2.7.0: it reads "laptop_work_status" exactly as before.
-- If the view's rules ever change: change laptop_work_status_live, then SELECT laptop_work_status_rebuild().
-- Reverse: DROP TRIGGER trg_work_status ON <each of inspections, laptop_work_events, final_qc_checks, material_changes, laptops>;
--          DROP FUNCTION laptop_work_status_touch(), laptop_work_status_refresh(uuid), laptop_work_status_rebuild(), laptop_work_status_drift();
--          DROP TABLE laptop_work_status; ALTER VIEW laptop_work_status_live RENAME TO laptop_work_status;

ALTER VIEW laptop_work_status RENAME TO laptop_work_status_live;
CREATE TABLE laptop_work_status AS SELECT * FROM laptop_work_status_live;
ALTER TABLE laptop_work_status ADD PRIMARY KEY (laptop_id);
CREATE INDEX ix_work_status_status ON laptop_work_status (status);
CREATE INDEX ix_work_status_states ON laptop_work_status (hardware_state, software_state, qc_state, ecommerce_state, overall_state);
CREATE INDEX ix_work_status_serial ON laptop_work_status (upper(serial_number));

-- Recomputes one laptop. The advisory lock makes two changes to the same laptop wait for each other, so the later one
-- always sees the earlier one's committed rows.
CREATE FUNCTION laptop_work_status_refresh(target uuid) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    IF target IS NULL THEN RETURN; END IF;
    PERFORM pg_advisory_xact_lock(hashtextextended('laptop_work_status:' || target::text, 0));
    DELETE FROM laptop_work_status WHERE laptop_id = target;
    INSERT INTO laptop_work_status SELECT * FROM laptop_work_status_live WHERE laptop_id = target;
END $$;

CREATE FUNCTION laptop_work_status_touch() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'INSERT' THEN PERFORM laptop_work_status_refresh(OLD.laptop_id); END IF;
    IF TG_OP <> 'DELETE' AND (TG_OP = 'INSERT' OR NEW.laptop_id IS DISTINCT FROM OLD.laptop_id OR NEW IS DISTINCT FROM OLD) THEN PERFORM laptop_work_status_refresh(NEW.laptop_id); END IF;
    RETURN NULL;
END $$;

CREATE TRIGGER trg_work_status AFTER INSERT OR UPDATE OR DELETE ON inspections        FOR EACH ROW EXECUTE FUNCTION laptop_work_status_touch();
CREATE TRIGGER trg_work_status AFTER INSERT OR UPDATE OR DELETE ON laptop_work_events FOR EACH ROW EXECUTE FUNCTION laptop_work_status_touch();
CREATE TRIGGER trg_work_status AFTER INSERT OR UPDATE OR DELETE ON final_qc_checks    FOR EACH ROW EXECUTE FUNCTION laptop_work_status_touch();
CREATE TRIGGER trg_work_status AFTER INSERT OR UPDATE OR DELETE ON material_changes   FOR EACH ROW EXECUTE FUNCTION laptop_work_status_touch();
CREATE TRIGGER trg_work_status AFTER INSERT OR UPDATE OR DELETE ON laptops            FOR EACH ROW EXECUTE FUNCTION laptop_work_status_touch();

-- Everything again from the rules (after a change to the view, or if drift is ever reported).
CREATE FUNCTION laptop_work_status_rebuild() RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE n bigint;
BEGIN
    LOCK TABLE laptop_work_status IN EXCLUSIVE MODE;
    DELETE FROM laptop_work_status;
    INSERT INTO laptop_work_status SELECT * FROM laptop_work_status_live;
    GET DIAGNOSTICS n = ROW_COUNT;
    RETURN n;
END $$;

-- How many laptops differ between the table and the rules. Must be 0. (Reads every laptop: for checks, not for pages.)
CREATE FUNCTION laptop_work_status_drift() RETURNS bigint LANGUAGE sql STABLE AS $$
    SELECT count(*) FROM (
        (SELECT * FROM laptop_work_status EXCEPT SELECT * FROM laptop_work_status_live)
        UNION ALL
        (SELECT * FROM laptop_work_status_live EXCEPT SELECT * FROM laptop_work_status)) d
$$;

-- The inspection list reads newest first.
CREATE INDEX IF NOT EXISTS ix_inspections_completed ON inspections (completed_at DESC) WHERE is_latest;
