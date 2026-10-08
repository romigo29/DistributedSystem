CREATE OR REPLACE VIEW rental_details AS
SELECT r.*, p.id AS paymentid
FROM rentals r LEFT JOIN payments p ON p.rentalid = r.id;

CREATE OR REPLACE FUNCTION search_cars(p_city TEXT)
RETURNS SETOF cars LANGUAGE sql STABLE AS $$
    SELECT c.* FROM cars c JOIN locations l ON l.id = c.locationid
    WHERE p_city IS NULL OR lower(l.city) = lower(p_city)
    ORDER BY c.id;
$$;

CREATE OR REPLACE FUNCTION has_conflicting_rental(p_car INTEGER, p_start DATE, p_end DATE)
RETURNS BOOLEAN LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT 1 FROM rentals
        WHERE carid = p_car AND status IN (0, 1)
          AND startdate <= p_end AND enddate >= p_start
    );
$$;

CREATE OR REPLACE FUNCTION get_car(p_id INTEGER)
RETURNS SETOF cars LANGUAGE sql AS $$
    SELECT * FROM cars WHERE id = p_id FOR UPDATE;
$$;

CREATE OR REPLACE FUNCTION get_rental(p_id INTEGER)
RETURNS SETOF rental_details LANGUAGE plpgsql AS $$
BEGIN
    PERFORM 1 FROM rentals WHERE id = p_id FOR UPDATE;
    RETURN QUERY SELECT * FROM rental_details WHERE id = p_id;
END;
$$;

CREATE OR REPLACE PROCEDURE add_rental(
    p_car INTEGER, p_customer INTEGER, p_pickup INTEGER,
    p_start DATE, p_end DATE, p_status INTEGER, INOUT p_id INTEGER)
LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO rentals (carid, customerid, pickuplocationid, startdate, enddate, status)
    VALUES (p_car, p_customer, p_pickup, p_start, p_end, p_status)
    RETURNING id INTO p_id;
END;
$$;

CREATE OR REPLACE PROCEDURE add_payment(
    p_rental INTEGER, p_amount BIGINT, p_status INTEGER, INOUT p_id INTEGER)
LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO payments (rentalid, amountcents, status)
    VALUES (p_rental, p_amount, p_status)
    RETURNING id INTO p_id;
END;
$$;

CREATE OR REPLACE PROCEDURE save_rental(
    p_id INTEGER, p_status INTEGER, p_returned TIMESTAMPTZ, p_location INTEGER)
LANGUAGE plpgsql AS $$
BEGIN
    UPDATE rentals SET status = p_status, actualreturndate = p_returned,
        returnlocationid = p_location WHERE id = p_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Аренда не найдена';
    END IF;
END;
$$;

CREATE OR REPLACE PROCEDURE complete_payment(p_rental INTEGER, p_paid TIMESTAMPTZ)
LANGUAGE plpgsql AS $$
BEGIN
    UPDATE payments SET status = 1, paidat = p_paid
    WHERE rentalid = p_rental AND status = 0;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Не найден ожидающий оплаты платёж аренды';
    END IF;
END;
$$;
