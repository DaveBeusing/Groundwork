# WP18 implementation profile refinements

Status: ACCEPTED AS A BOUNDED IMPLEMENTATION PROFILE. These narrow refinements complete details of the frozen contract without changing the owner-authorized two-lane scope, reserved byte caps, serial default, authority or any qualification gate. Base freeze a501b380aaac880261237cd7e8a44f806c4a222c; contract canonical SHA2568B76BC4B90004F6BC7F0A7C0D45E2F935CCF9888A89F59E8F4EDAAC652354107.

## Trusted source failure value

SynchronousLaneOutcome is a readonly value containing explicit status and optional original Exception reference, with a released-read failure constructor. It is not a new heap envelope or publication capability. The original cause is retained for existing Jobs fault/evidence handling after the trusted source has returned through read finally. A thrown acquisition/release infrastructure error still means unproved release/Incomplete and retained custody. Use explicit status comparisons, not record-generated generic comparers in the hot path. Outcome references occupy the already reserved two-lane state allowance; the152/136 per-body arrays are unchanged. Fault-only EDI/reporting allocations remain raw and do not qualify a normal-zero claim. Raw JSON observations expose bounded type/status metadata, not arbitrary Exception/Data serialization.

## Initial composition handler bound

The opt-in factory accepts at most TWO supplied public handlers in addition to its two private residents. Default JobScheduler constructors remain unrestricted and unchanged. Check Count before copying/allocating the combined map, then also bound actual enumeration to two entries BEFORE adding any third entry; reject an inconsistent/mutating input rather than allocating an unbounded copy. All accepted public handlers and their existing protected-handler subset are preserved; private IDs are distinct and never publicly submittable. Reject protected worker/queue reservations that leave fewer than the two required resident bootstrap credits. This is profile refusal, not a bypass of protected capacity or a memory PASS.

The32KiB bootstrap reservation must still be audited at the accepted maximum composition and simultaneous ordinary activity; limiting map cardinality alone proves neither CLR object/native-handle/stack usage nor physical peak. Caller callbacks remain trusted composition inputs; arbitrary caller-executed code is not represented as a bounded engine allocation proof. Tests include rejection of a three-handler opt-in map, inconsistent enumeration and unchanged ordinary-constructor admission.
