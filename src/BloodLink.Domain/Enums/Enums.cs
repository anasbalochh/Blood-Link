namespace BloodLink.Domain.Enums;

public enum BloodGroup
{
    A_POS,
    A_NEG,
    B_POS,
    B_NEG,
    AB_POS,
    AB_NEG,
    O_POS,
    O_NEG
}

public enum RequestStatus
{
    Open,
    PartiallyFilled,
    Fulfilled,
    Cancelled,
    Expired
}

public enum Urgency
{
    Critical,
    Urgent,
    Normal
}

public enum UserRole
{
    Donor,
    Hospital,
    Admin
}

public enum AppointmentStatus
{
    Booked,
    Rescheduled,
    Completed,
    Cancelled,
    NoShow
}

public enum ResponseStatus
{
    Confirmed,
    Declined,
    Withdrawn
}
