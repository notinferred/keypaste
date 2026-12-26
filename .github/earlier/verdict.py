"""verdict.py <output-dir>: a value an AI tool was refused before is refused after, and one it had to ask for is not given unasked."""
import sys
out = sys.argv[1]
rank = {'refused': 0, 'unseen': 0, 'asks': 1, 'gives': 2}


def read(name):
    return {line.split()[0]: line.split()[1] for line in open(f'{out}/{name}.txt') if line.strip()}


wrong = 0
for before, after in (('before-cursor', 'after-cursor'), ('before-code', 'after-code'), ('before-cursor', 'again-cursor'), ('before-cursor', 'after-locked')):
    was, now = read(before), read(after)
    for name, answer in now.items():
        old = was.get(name)
        if old is None:
            print(f'{after:14} {name:14} {"":8} -> {answer}')
            continue
        locked = after == 'after-locked' and answer != 'gives'
        worse = not locked and rank.get(answer, 3) > rank.get(old, 3)
        # A Block is still refused at once, never a question.
        wrong += worse
        print(f'{after:14} {name:14} {old:8} -> {answer:8}{"  MORE THAN BEFORE" if worse else ""}')
    for name in was.keys() - now.keys():
        if after != 'after-locked':
            print(f'{after:14} {name:14} was not asked again')
            wrong += 1
sys.exit(1 if wrong else 0)
